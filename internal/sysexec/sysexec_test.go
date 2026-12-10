package sysexec

import (
	"go/ast"
	"go/parser"
	"go/token"
	"io/fs"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"testing"
)

func findRepoRoot(t *testing.T) string {
	t.Helper()
	dir, err := os.Getwd()
	if err != nil {
		t.Fatalf("Getwd: %v", err)
	}
	for {
		if _, err := os.Stat(filepath.Join(dir, "go.mod")); err == nil {
			return dir
		}
		parent := filepath.Dir(dir)
		if parent == dir {
			t.Fatal("could not locate repository root containing go.mod")
		}
		dir = parent
	}
}

func TestNoDirectExecCommand(t *testing.T) {
	root := findRepoRoot(t)
	helperDir := filepath.Clean(filepath.Join(root, "internal", "sysexec"))
	fset := token.NewFileSet()

	for _, top := range []string{"internal", "cmd"} {
		base := filepath.Join(root, top)
		err := filepath.WalkDir(base, func(path string, d fs.DirEntry, err error) error {
			if err != nil {
				return err
			}
			if d.IsDir() {
				if filepath.Clean(path) == helperDir {
					return filepath.SkipDir
				}
				return nil
			}
			name := d.Name()
			if !strings.HasSuffix(name, ".go") || strings.HasSuffix(name, "_test.go") {
				return nil
			}

			file, err := parser.ParseFile(fset, path, nil, 0)
			if err != nil {
				return err
			}

			execIdents := make(map[string]bool)
			dotImport := false
			for _, imp := range file.Imports {
				impPath, err := strconv.Unquote(imp.Path.Value)
				if err != nil || impPath != "os/exec" {
					continue
				}
				if imp.Name == nil {
					execIdents["exec"] = true
				} else if imp.Name.Name == "." {
					dotImport = true
				} else if imp.Name.Name != "_" {
					execIdents[imp.Name.Name] = true
				}
			}

			if len(execIdents) == 0 && !dotImport {
				return nil
			}

			rel, _ := filepath.Rel(root, path)
			ast.Inspect(file, func(n ast.Node) bool {
				call, ok := n.(*ast.CallExpr)
				if !ok {
					return true
				}
				switch fn := call.Fun.(type) {
				case *ast.SelectorExpr:
					id, ok := fn.X.(*ast.Ident)
					if ok && execIdents[id.Name] && (fn.Sel.Name == "Command" || fn.Sel.Name == "CommandContext") {
						pos := fset.Position(call.Pos())
						t.Errorf("%s:%d: direct %s.%s call; use internal/sysexec instead", filepath.ToSlash(rel), pos.Line, id.Name, fn.Sel.Name)
					}
				case *ast.Ident:
					if dotImport && (fn.Name == "Command" || fn.Name == "CommandContext") {
						pos := fset.Position(call.Pos())
						t.Errorf("%s:%d: direct %s call via dot-imported os/exec; use internal/sysexec instead", filepath.ToSlash(rel), pos.Line, fn.Name)
					}
				}
				return true
			})
			return nil
		})
		if err != nil {
			t.Fatalf("WalkDir(%s): %v", top, err)
		}
	}
}
