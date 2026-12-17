package proto

import (
	"encoding/binary"
	"errors"
	"math"
)

// ErrShort is set on a Reader that ran past the end of its buffer.
var ErrShort = errors.New("proto: short buffer")

// ErrOverflow is set when a varint is longer than 5 bytes.
var ErrOverflow = errors.New("proto: varint overflow")

// Writer appends little-endian primitives to B.
type Writer struct{ B []byte }

func (w *Writer) U8(v uint8)   { w.B = append(w.B, v) }
func (w *Writer) U16(v uint16) { w.B = binary.LittleEndian.AppendUint16(w.B, v) }
func (w *Writer) F32(f float32) {
	w.B = binary.LittleEndian.AppendUint32(w.B, math.Float32bits(f))
}

// Uvar writes an unsigned LEB128 varint.
func (w *Writer) Uvar(v uint32) {
	for v >= 0x80 {
		w.B = append(w.B, byte(v)|0x80)
		v >>= 7
	}
	w.B = append(w.B, byte(v))
}

// Zz writes a zigzag-encoded signed varint.
func (w *Writer) Zz(n int32) { w.Uvar(uint32(n<<1) ^ uint32(n>>31)) }

// Reader reads what Writer wrote. The first error sticks in Err and later
// reads return zero values, so callers check Err once at the end.
type Reader struct {
	B   []byte
	Off int
	Err error
}

func (r *Reader) Remaining() int { return len(r.B) - r.Off }

func (r *Reader) U8() uint8 {
	if r.Err != nil || r.Off+1 > len(r.B) {
		r.Err = ErrShort
		return 0
	}
	v := r.B[r.Off]
	r.Off++
	return v
}

func (r *Reader) U16() uint16 {
	if r.Err != nil || r.Off+2 > len(r.B) {
		r.Err = ErrShort
		return 0
	}
	v := binary.LittleEndian.Uint16(r.B[r.Off:])
	r.Off += 2
	return v
}

func (r *Reader) F32() float32 {
	if r.Err != nil || r.Off+4 > len(r.B) {
		r.Err = ErrShort
		return 0
	}
	v := math.Float32frombits(binary.LittleEndian.Uint32(r.B[r.Off:]))
	r.Off += 4
	return v
}

func (r *Reader) Uvar() uint32 {
	if r.Err != nil {
		return 0
	}
	var v uint32
	for i := 0; i < 5; i++ {
		if r.Off >= len(r.B) {
			r.Err = ErrShort
			return 0
		}
		b := r.B[r.Off]
		r.Off++
		v |= uint32(b&0x7f) << (7 * uint(i))
		if b < 0x80 {
			return v
		}
	}
	r.Err = ErrOverflow
	return 0
}

func (r *Reader) Zz() int32 {
	z := r.Uvar()
	return int32(z>>1) ^ -int32(z&1)
}

// Quantization helpers shared by the codec and the game.

// QPos converts world units to decis (0.1 unit), clamped to uint16.
func QPos(v float32) uint16 {
	q := math.Floor(float64(v)*10 + 0.5)
	if !(q > 0) { // also catches NaN
		return 0
	}
	if q > 65535 {
		return 65535
	}
	return uint16(q)
}

// DPos converts decis back to world units.
func DPos(q uint16) float32 { return float32(q) / 10 }

// QAng converts radians to a u16 angle.
func QAng(rad float64) uint16 {
	v := math.Mod(rad/(2*math.Pi), 1)
	if v < 0 {
		v++
	}
	return uint16(int32(math.Floor(v*65536+0.5)) & 0xffff)
}

// DAng converts a u16 angle to radians in [0, 2π).
func DAng(a uint16) float64 { return float64(a) / 65536 * 2 * math.Pi }
