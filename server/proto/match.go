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

type MapDef struct {
	W         float32     `json:"w"`
	H         float32     `json:"h"`
	Obstacles []Obstacle  `json:"obstacles"`
	Spawns    []Spawn     `json:"spawns"`
	Pickups   []PickupDef `json:"pickups"`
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
}

type MatchStart struct {
	Type      string `json:"type"`
	Mode      string `json:"mode"`
	Countdown int    `json:"countdown"`
	Pid       int    `json:"pid"`
	Map       MapDef `json:"map"`
	Rules     Rules  `json:"rules"`
}

type ScoreEntry struct {
	Pid    int    `json:"pid"`
	Name   string `json:"name"`
	Kills  int    `json:"kills"`
	Deaths int    `json:"deaths"`
	Score  int    `json:"score"`
}

type MatchEnd struct {
	Type   string       `json:"type"`
	Winner int          `json:"winner"`
	Reason string       `json:"reason"`
	Scores []ScoreEntry `json:"scores"`
}
