package tray

import (
	"bytes"
	"encoding/binary"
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

var iconCache = map[iconState][]byte{}

func iconBytes(s iconState) []byte {
	if b, ok := iconCache[s]; ok {
		return b
	}
	b := buildICO(stateColors[s], 16, 24, 32, 48)
	iconCache[s] = b
	return b
}

// buildICO renders the route glyph (two nodes joined by a curved path) on a
// rounded tile in the state colour and packs the sizes into a PNG-based .ico.
func buildICO(c color.NRGBA, sizes ...int) []byte {
	pngs := make([][]byte, len(sizes))
	for i, sz := range sizes {
		var buf bytes.Buffer
		_ = png.Encode(&buf, renderGlyph(sz, c))
		pngs[i] = buf.Bytes()
	}

	var out bytes.Buffer
	_ = binary.Write(&out, binary.LittleEndian, [3]uint16{0, 1, uint16(len(sizes))})
	offset := 6 + 16*len(sizes)
	for i, sz := range sizes {
		dim := byte(sz)
		if sz >= 256 {
			dim = 0
		}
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

func renderGlyph(size int, c color.NRGBA) *image.NRGBA {
	const ss = 4 // supersampling factor for anti-aliasing
	img := image.NewNRGBA(image.Rect(0, 0, size, size))
	n := float64(size)
	radius := n * 0.24
	// Path from the lower-left node to the upper-right node (a soft "S").
	nodeA := [2]float64{n * 0.30, n * 0.70}
	nodeB := [2]float64{n * 0.70, n * 0.30}
	nodeR := n * 0.115
	stroke := math.Max(1.2, n*0.085)

	for y := 0; y < size; y++ {
		for x := 0; x < size; x++ {
			var tileCov, glyphCov float64
			for sy := 0; sy < ss; sy++ {
				for sx := 0; sx < ss; sx++ {
					px := float64(x) + (float64(sx)+0.5)/ss
					py := float64(y) + (float64(sy)+0.5)/ss
					if inRoundRect(px, py, 0.5, 0.5, n-0.5, n-0.5, radius) {
						tileCov++
						if dist(px, py, nodeA) <= nodeR || dist(px, py, nodeB) <= nodeR ||
							nearCurve(px, py, nodeA, nodeB, n) <= stroke/2 {
							glyphCov++
						}
					}
				}
			}
			total := float64(ss * ss)
			if tileCov == 0 {
				continue
			}
			// Blend white glyph over the coloured tile.
			g := glyphCov / tileCov
			r := float64(c.R)*(1-g) + 255*g
			gr := float64(c.G)*(1-g) + 255*g
			b := float64(c.B)*(1-g) + 255*g
			img.SetNRGBA(x, y, color.NRGBA{uint8(r), uint8(gr), uint8(b), uint8(255 * tileCov / total)})
		}
	}
	return img
}

func dist(x, y float64, p [2]float64) float64 { return math.Hypot(x-p[0], y-p[1]) }

func inRoundRect(x, y, x0, y0, x1, y1, r float64) bool {
	cx := math.Max(x0+r, math.Min(x, x1-r))
	cy := math.Max(y0+r, math.Min(y, y1-r))
	return math.Hypot(x-cx, y-cy) <= r
}

// nearCurve returns the approximate distance from (x,y) to a cubic Bézier
// going from a (heading right) to b (arriving from the left).
func nearCurve(x, y float64, a, b [2]float64, n float64) float64 {
	c1 := [2]float64{b[0], a[1]}
	c2 := [2]float64{a[0], b[1]}
	best := math.MaxFloat64
	const steps = 48
	for i := 0; i <= steps; i++ {
		t := float64(i) / steps
		mt := 1 - t
		px := mt*mt*mt*a[0] + 3*mt*mt*t*c1[0] + 3*mt*t*t*c2[0] + t*t*t*b[0]
		py := mt*mt*mt*a[1] + 3*mt*mt*t*c1[1] + 3*mt*t*t*c2[1] + t*t*t*b[1]
		if d := math.Hypot(x-px, y-py); d < best {
			best = d
		}
	}
	return best
}
