package proto

// Player/self flag bits (docs/protocol.md section 5.3).
const (
	FlagAlive     = 1 << 0
	FlagShield    = 1 << 1
	FlagOverdrive = 1 << 2
	FlagMine      = 1 << 3
	FlagSpawnProt = 1 << 4
	FlagDashing   = 1 << 5
	FlagBounty    = 1 << 6
)

// SelfState is the receiver's own ship, exact (float32 position) so the client can reconcile.
type SelfState struct {
	X, Y        float32
	DashLeft    uint8
	DashCd      uint16
	MoveDir     uint8
	Hp, Ammo    uint8
	Flags       uint8
	Score       uint8
	Streak      uint8
	ShieldDs    uint8
	OverdriveDs uint8
}

// PlayerState is another ship, quantized (positions in decis, angle as u16).
type PlayerState struct {
	Pid   uint8
	X, Y  uint16
	Ang   uint16
	Hp    uint8
	Flags uint8
	Score uint8
}

// MineState is a mine on the map.
type MineState struct {
	ID, Pid uint8
	X, Y    uint16
	Armed   uint8
}

// Snapshot is the match state at one tick. Players lists every ship, including the
// receiver's; encoders skip the entry whose Pid == SelfPid.
type Snapshot struct {
	Tick    uint32
	TimeMs  uint32
	Ack     uint32
	Phase   uint8
	Clock   uint16
	SelfPid uint8
	Self    SelfState
	Players []PlayerState
	Pickups uint32
	Mines   []MineState
	StormR  uint16
}

// Event kinds (binary codes).
const (
	EvShot         = 1
	EvHit          = 2
	EvKill         = 3
	EvPickup       = 4
	EvStreak       = 5
	EvBounty       = 6
	EvStormWarning = 7
	EvStormShrink  = 8
	EvRoulette     = 9
	EvMinePlaced   = 10
	EvMineArmed    = 11
	EvMineExploded = 12
	EvRespawn      = 13
	EvDash         = 14
)

// Event is one game event. Field use per kind is documented in docs/protocol.md section 5.4.
// X, Y are world units here; the binary codec quantizes them.
type Event struct {
	Kind   uint8
	Pid    uint8
	Target uint8
	ID     uint32
	X, Y   float32
	Ang    float32 // radians
	A, B   uint32
	C      uint32
	Ms     uint32
}
