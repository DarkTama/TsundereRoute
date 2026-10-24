package web

import (
	"embed"
	"io/fs"
	"net/http"
)

//go:embed *
var content embed.FS

// GetFileSystem returns an http.FileSystem serving the embedded web assets
func GetFileSystem() (http.FileSystem, error) {
	// The embed.FS contains files at root of this package (index.html, style.css, app.js)
	return http.FS(content), nil
}

// GetFS returns the raw fs.FS
func GetFS() fs.FS {
	return content
}
