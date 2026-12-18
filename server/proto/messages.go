// Package proto defines the Neon Arena wire protocol (see docs/protocol.md).
package proto

import (
	"encoding/json"
	"errors"
	"fmt"
)

// Message types (JSON "type" field).
const (
	TCreateRoom  = "create_room"
	TJoinRoom    = "join_room"
	TReconnect   = "reconnect"
	TReady       = "ready"
	TSettings    = "settings"
	TStart       = "start"
	TLeave       = "leave"
	TPing        = "ping"
	TPong        = "pong"
	TInput       = "input"
	TWelcome     = "welcome"
	TRoomCreated = "room_created"
	TRoomJoined  = "room_joined"
	TRoomLeft    = "room_left"
	TPlayerList  = "player_list"
	TMatchStart  = "match_start"
	TMatchEnd    = "match_end"
	TSnapshot    = "snapshot"
	TEvent       = "event"
	TError       = "error"
)

// Binary type bytes (first byte of a binary frame).
const (
	BInput    = 1
	BSnapshot = 2
	BEvent    = 3
	BPing     = 4
	BPong     = 5
)

// Error codes.
const (
	ErrRoomNotFound    = "room_not_found"
	ErrRoomFull        = "room_full"
	ErrNameInvalid     = "name_invalid"
	ErrRateLimited     = "rate_limited"
	ErrBadToken        = "bad_token"
	ErrNotHost         = "not_host"
	ErrNotReady        = "not_ready"
	ErrBadMessage      = "bad_message"
	ErrModeUnsupported = "mode_unsupported"
	ErrInMatch         = "in_match"
)

// Game modes.
const (
	ModeFFA         = "ffa"
	ModeLagRoulette = "lag_roulette"
	ModeTeams       = "teams"
	ModeKoTH        = "koth"
)

// Room phases.
const (
	PhaseLobby     = 0
	PhaseCountdown = 1
	PhasePlaying   = 2
	PhaseEnded     = 3
)

// NoPlayer is the pid meaning "nobody / the world".
const NoPlayer = 255

// MaxBundle is the maximum number of inputs in one input message.
const MaxBundle = 4

// ---- client -> server ------------------------------------------------------

type Envelope struct {
	Type string `json:"type"`
}

type CreateRoom struct {
	Type string `json:"type"`
	Name string `json:"name"`
	Mode string `json:"mode"`
}

type JoinRoom struct {
	Type string `json:"type"`
	Room string `json:"room"`
	Name string `json:"name"`
}

type Reconnect struct {
	Type  string `json:"type"`
	Token string `json:"token"`
}

type Ready struct {
	Type  string `json:"type"`
	Ready bool   `json:"ready"`
}

type Settings struct {
	Type string `json:"type"`
	Mode string `json:"mode"`
}

type PingMsg struct {
	Type string `json:"type"`
	T    uint32 `json:"t"`
}

type PongMsg struct {
	Type string `json:"type"`
	T    uint32 `json:"t"`
	ST   uint32 `json:"st"`
}

// InputItem is one 1/60 s input step.
type InputItem struct {
	Buttons uint8
	Aim     uint16
}

// InputBundle is 1..MaxBundle consecutive inputs; item i has sequence number Seq+i.
type InputBundle struct {
	Seq   uint32
	VT    uint32
	N     int
	Items [MaxBundle]InputItem
}

type inputJSON struct {
	Type    string `json:"type"`
	Seq     uint32 `json:"seq"`
	Buttons uint8  `json:"buttons"`
	Aim     uint16 `json:"aim"`
	VT      uint32 `json:"vt"`
}

// Input button bits.
const (
	BtnUp    = 1
	BtnDown  = 2
	BtnLeft  = 4
	BtnRight = 8
	BtnFire  = 16
	BtnDash  = 32
	BtnMine  = 64
)

// StartMsg and LeaveMsg are bare messages.
type StartMsg struct{}
type LeaveMsg struct{}

// ErrParse is returned for undecodable client messages.
var ErrParse = errors.New("bad message")

// ParseClient decodes one client message (JSON or binary) into one of:
// *CreateRoom, *JoinRoom, *Reconnect, *Ready, *Settings, *StartMsg, *LeaveMsg,
// *PingMsg, *PongMsg, *InputBundle.
func ParseClient(data []byte) (any, error) {
	if len(data) == 0 {
		return nil, ErrParse
	}
	if data[0] == '{' {
		return parseClientJSON(data)
	}
	return parseClientBinary(data)
}

func parseClientJSON(data []byte) (any, error) {
	var env Envelope
	if err := json.Unmarshal(data, &env); err != nil {
		return nil, ErrParse
	}
	var out any
	switch env.Type {
	case TCreateRoom:
		out = new(CreateRoom)
	case TJoinRoom:
		out = new(JoinRoom)
	case TReconnect:
		out = new(Reconnect)
	case TReady:
		out = new(Ready)
	case TSettings:
		out = new(Settings)
	case TStart:
		return &StartMsg{}, nil
	case TLeave:
		return &LeaveMsg{}, nil
	case TPing:
		out = new(PingMsg)
	case TPong:
		out = new(PongMsg)
	case TInput:
		var in inputJSON
		if err := json.Unmarshal(data, &in); err != nil {
			return nil, ErrParse
		}
		b := &InputBundle{Seq: in.Seq, VT: in.VT, N: 1}
		b.Items[0] = InputItem{Buttons: in.Buttons, Aim: in.Aim}
		return b, nil
	default:
		return nil, fmt.Errorf("%w: unknown type %q", ErrParse, env.Type)
	}
	if err := json.Unmarshal(data, out); err != nil {
		return nil, ErrParse
	}
	return out, nil
}

func parseClientBinary(data []byte) (any, error) {
	r := Reader{B: data, Off: 1}
	switch data[0] {
	case BInput:
		b := &InputBundle{}
		b.Seq = r.Uvar()
		b.VT = r.Uvar()
		n := int(r.U8())
		if n < 1 || n > MaxBundle {
			return nil, ErrParse
		}
		b.N = n
		for i := 0; i < n; i++ {
			b.Items[i].Buttons = r.U8()
			b.Items[i].Aim = r.U16()
		}
		if r.Err != nil {
			return nil, ErrParse
		}
		return b, nil
	case BPing:
		t := r.Uvar()
		if r.Err != nil {
			return nil, ErrParse
		}
		return &PingMsg{Type: TPing, T: t}, nil
	case BPong:
		t := r.Uvar()
		var st uint32
		if r.Remaining() > 0 {
			st = r.Uvar()
		}
		if r.Err != nil {
			return nil, ErrParse
		}
		return &PongMsg{Type: TPong, T: t, ST: st}, nil
	}
	return nil, fmt.Errorf("%w: unknown binary type %d", ErrParse, data[0])
}

// EncodeInput builds a binary input message (used by bots and tests; mirrors the C# client).
func EncodeInput(b *InputBundle) []byte {
	var w Writer
	w.U8(BInput)
	w.Uvar(b.Seq)
	w.Uvar(b.VT)
	w.U8(uint8(b.N))
	for i := 0; i < b.N; i++ {
		w.U8(b.Items[i].Buttons)
		w.U16(b.Items[i].Aim)
	}
	return w.B
}

// EncodePing / EncodePong build the binary heartbeat messages.
func EncodePing(t uint32) []byte {
	var w Writer
	w.U8(BPing)
	w.Uvar(t)
	return w.B
}

func EncodePong(t uint32, st uint32, withST bool) []byte {
	var w Writer
	w.U8(BPong)
	w.Uvar(t)
	if withST {
		w.Uvar(st)
	}
	return w.B
}

// ---- server -> client ------------------------------------------------------

type Welcome struct {
	Type     string `json:"type"`
	ID       string `json:"id"`
	Token    string `json:"token"`
	IP       string `json:"ip"`
	Proto    string `json:"proto"`
	Delta    bool   `json:"delta"`
	TickRate int    `json:"tickRate"`
	ST       uint32 `json:"st"`
	Masked   bool   `json:"masked"`
}

type RoomCreated struct {
	Type string `json:"type"`
	Room string `json:"room"`
}

type RoomJoined struct {
	Type string `json:"type"`
	Room string `json:"room"`
	Pid  int    `json:"pid"`
	Host bool   `json:"host"`
	Mode string `json:"mode"`
	Max  int    `json:"max"`
}

type RoomLeft struct {
	Type string `json:"type"`
}

type PlayerEntry struct {
	Pid       int    `json:"pid"`
	Name      string `json:"name"`
	IP        string `json:"ip"`
	Ping      int    `json:"ping"`
	Jitter    int    `json:"jitter"`
	Ready     bool   `json:"ready"`
	Host      bool   `json:"host"`
	Connected bool   `json:"connected"`
}

type PlayerList struct {
	Type    string        `json:"type"`
	Room    string        `json:"room"`
	Mode    string        `json:"mode"`
	Max     int           `json:"max"`
	Phase   int           `json:"phase"`
	Players []PlayerEntry `json:"players"`
}

type ErrorMsg struct {
	Type    string `json:"type"`
	Code    string `json:"code"`
	Message string `json:"message"`
}

// NewError builds an error message.
func NewError(code, msg string) *ErrorMsg {
	return &ErrorMsg{Type: TError, Code: code, Message: msg}
}

// ---- frames ----------------------------------------------------------------

// Frame is a message pre-encoded for both wire formats, so one encode serves
// every recipient. Bin may be nil when only JSON exists (control messages).
type Frame struct {
	JSON []byte
	Bin  []byte
}

// JSONFrame marshals v as a JSON-only frame.
func JSONFrame(v any) *Frame {
	b, err := json.Marshal(v)
	if err != nil {
		panic(err) // programming error: protocol structs are always marshalable
	}
	return &Frame{JSON: b}
}
