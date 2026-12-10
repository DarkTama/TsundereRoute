package tray

import (
	"bytes"
	"embed"
	"encoding/binary"
	"fmt"
	"image"
	"image/color"
	"image/png"
	"math"
)

// Icon states shown in the notification area.
type iconState int

const (
	iconOK       iconState = iota // primary link carrying traffic
	iconFailover                  // secondary link carrying traffic
	iconDown                      // nothing works
	iconIdle                      // starting / monitoring only
)

var stateColors = map[iconState]color.NRGBA{
	iconOK:       {0x22, 0xc5, 0x5e, 0xff},
	iconFailover: {0xf5, 0x9e, 0x0b, 0xff},
	iconDown:     {0xef, 0x44, 0x44, 0xff},
	iconIdle:     {0x94, 0xa3, 0xb8, 0xff},
}

// Mono logo colours for a dark and a light taskbar.
var (
	monoOnDark  = color.NRGBA{0xff, 0xff, 0xff, 0xff}
	monoOnLight = color.NRGBA{0x1f, 0x1f, 0x1f, 0xff}
)

// The logo masks come from assets/logo (see scripts/render-logo.mjs); only
// their alpha channel is used.
//
//go:embed assets/logo-16.png assets/logo-20.png assets/logo-24.png assets/logo-32.png
var logoFS embed.FS

type iconKey struct {
	state iconState
	light bool
	size  int
}

var iconCache = map[iconKey][]byte{}

// iconBytes returns the .ico for a state on a light or dark taskbar whose icons
// are size pixels (16, 20, 24 or 32).
//
// systray loads icons at the large-icon size (twice the tray size) and the
// shell scales them back down, so the file also carries a pixel-doubled copy:
// that way the hand-tuned pixels reach the taskbar unblurred.
func iconBytes(s iconState, light bool, size int) []byte {
	k := iconKey{s, light, size}
	if b, ok := iconCache[k]; ok {
		return b
	}
	img := renderIcon(s, light, size)
	b := buildICO(img, double(img))
	iconCache[k] = b
	return b
}

// traySize snaps a taskbar DPI to the nearest rendered icon size.
func traySize(dpi int) int {
	switch {
	case dpi <= 96:
		return 16
	case dpi <= 120:
		return 20
	case dpi <= 144:
		return 24
	default:
		return 32
	}
}

// renderIcon tints the mono logo for the taskbar theme and adds the status dot
// in the bottom-right corner, with a transparent gap around it.
func renderIcon(s iconState, light bool, size int) *image.NRGBA {
	mask := logoMask(size)
	mono := monoOnDark
	if light {
		mono = monoOnLight
	}
	dot := stateColors[s]
	radius := float64(size) * 3 / 16
	gap := radius + float64(size)/16
	centre := float64(size) - radius

	const ss = 4 // supersampling factor for the dot's anti-aliasing
	img := image.NewNRGBA(image.Rect(0, 0, size, size))
	for y := 0; y < size; y++ {
		for x := 0; x < size; x++ {
			var inDot, inGap float64
			for sy := 0; sy < ss; sy++ {
				for sx := 0; sx < ss; sx++ {
					d := math.Hypot(float64(x)+(float64(sx)+0.5)/ss-centre, float64(y)+(float64(sy)+0.5)/ss-centre)
					if d <= radius {
						inDot += 1.0 / (ss * ss)
					}
					if d <= gap {
						inGap += 1.0 / (ss * ss)
					}
				}
			}
			_, _, _, a := mask.At(x, y).RGBA()
			logoA := float64(a) / 0xffff * (1 - inGap)
			total := logoA + inDot
			if total == 0 {
				continue
			}
			mix := func(m, d uint8) uint8 {
				return uint8(math.Round((float64(m)*logoA + float64(d)*inDot) / total))
			}
			img.SetNRGBA(x, y, color.NRGBA{
				mix(mono.R, dot.R), mix(mono.G, dot.G), mix(mono.B, dot.B),
				uint8(math.Round(255 * math.Min(1, total))),
			})
		}
	}
	return img
}

// logoMask decodes an embedded logo; the files are fixed at build time, so a
// failure is a programming error.
func logoMask(size int) image.Image {
	b, err := logoFS.ReadFile(fmt.Sprintf("assets/logo-%d.png", size))
	if err != nil {
		panic(err)
	}
	img, err := png.Decode(bytes.NewReader(b))
	if err != nil {
		panic(err)
	}
	return img
}

func double(src *image.NRGBA) *image.NRGBA {
	b := src.Bounds()
	dst := image.NewNRGBA(image.Rect(0, 0, b.Dx()*2, b.Dy()*2))
	for y := 0; y < b.Dy()*2; y++ {
		for x := 0; x < b.Dx()*2; x++ {
			dst.SetNRGBA(x, y, src.NRGBAAt(x/2, y/2))
		}
	}
	return dst
}

// buildICO packs square images (under 256 px) into a PNG-based .ico.
func buildICO(imgs ...*image.NRGBA) []byte {
	pngs := make([][]byte, len(imgs))
	for i, img := range imgs {
		var buf bytes.Buffer
		_ = png.Encode(&buf, img)
		pngs[i] = buf.Bytes()
	}

	var out bytes.Buffer
	_ = binary.Write(&out, binary.LittleEndian, [3]uint16{0, 1, uint16(len(imgs))})
	offset := 6 + 16*len(imgs)
	for i, img := range imgs {
		dim := byte(img.Bounds().Dx())
		out.Write([]byte{dim, dim, 0, 0})
		_ = binary.Write(&out, binary.LittleEndian, uint16(1))  // planes
		_ = binary.Write(&out, binary.LittleEndian, uint16(32)) // bpp
		_ = binary.Write(&out, binary.LittleEndian, uint32(len(pngs[i])))
		_ = binary.Write(&out, binary.LittleEndian, uint32(offset))
		offset += len(pngs[i])
	}
	for _, p := range pngs {
		out.Write(p)
	}
	return out.Bytes()
}
