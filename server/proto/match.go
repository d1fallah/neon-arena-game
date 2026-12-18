package proto

// Obstacle is a rect (x,y = lower-left corner, w,h) or a circle (x,y = centre, r).
type Obstacle struct {
	Shape string  `json:"shape"`
	X     float32 `json:"x"`
	Y     float32 `json:"y"`
	W     float32 `json:"w"`
	H     float32 `json:"h"`
	R     float32 `json:"r"`
}

type Spawn struct {
	X float32 `json:"x"`
	Y float32 `json:"y"`
}

// PickupDef is a fixed pickup slot. Kind: 1 shield, 2 overdrive, 3 mine.
type PickupDef struct {
	X    float32 `json:"x"`
	Y    float32 `json:"y"`
	Kind int     `json:"kind"`
}

// Hill is a capture zone (King of the Hill).
type Hill struct {
	X float32 `json:"x"`
	Y float32 `json:"y"`
	R float32 `json:"r"`
}

type MapDef struct {
	W         float32     `json:"w"`
	H         float32     `json:"h"`
	Obstacles []Obstacle  `json:"obstacles"`
	Spawns    []Spawn     `json:"spawns"`
	Pickups   []PickupDef `json:"pickups"`
	Hills     []Hill      `json:"hills"` // King of the Hill zones; the active one rotates every Rules.HillPeriod s
}

// Rules are the numbers the client needs for prediction and rendering.
type Rules struct {
	TickRate          int     `json:"tickRate"`
	StepsPerSecond    int     `json:"stepsPerSecond"`
	ShipRadius        float32 `json:"shipRadius"`
	MoveStep          float32 `json:"moveStep"`
	DashStep          float32 `json:"dashStep"`
	DashSteps         int     `json:"dashSteps"`
	DashCooldownSteps int     `json:"dashCooldownSteps"`
	BulletSpeed       float32 `json:"bulletSpeed"`
	BulletLife        float32 `json:"bulletLife"`
	BulletRadius      float32 `json:"bulletRadius"`
	MaxHp             int     `json:"maxHp"`
	MaxAmmo           int     `json:"maxAmmo"`
	Damage            int     `json:"damage"`
	WinScore          int     `json:"winScore"`
	TimeLimit         int     `json:"timeLimit"`
	RespawnMs         int     `json:"respawnMs"`
	StormCenterX      float32 `json:"stormCenterX"`
	StormCenterY      float32 `json:"stormCenterY"`
	StormStart        float32 `json:"stormStart"`
	StormMin          float32 `json:"stormMin"`
	InterpMs          int     `json:"interpMs"`
	HillPeriod        int     `json:"hillPeriod"` // seconds each hill stays active; active index = (elapsed s / period) % len(hills)
}

type MatchStart struct {
	Type      string      `json:"type"`
	Mode      string      `json:"mode"`
	Countdown int         `json:"countdown"`
	Pid       int         `json:"pid"`
	Map       MapDef      `json:"map"`
	Rules     Rules       `json:"rules"`
	Team      int         `json:"team"`  // this player's team in Teams mode (0 or 1), else 0
	Teams     []TeamEntry `json:"teams"` // team of every player (Teams mode only)
}

type TeamEntry struct {
	Pid  int `json:"pid"`
	Team int `json:"team"`
}

type ScoreEntry struct {
	Pid    int    `json:"pid"`
	Name   string `json:"name"`
	Kills  int    `json:"kills"`
	Deaths int    `json:"deaths"`
	Score  int    `json:"score"`
	Team   int    `json:"team"`
}

type MatchEnd struct {
	Type       string       `json:"type"`
	Winner     int          `json:"winner"`
	WinnerTeam int          `json:"winnerTeam"` // Teams mode: winning team, -1 for a draw or other modes
	TeamScores []int        `json:"teamScores"`
	Reason     string       `json:"reason"`
	Scores     []ScoreEntry `json:"scores"`
}
