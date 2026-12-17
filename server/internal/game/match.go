package game

import (
	"time"

	"neonarena/server/proto"
)

// Phase 1 stub: the real match arrives in Phase 2.

type ship struct{}

type match struct{}

func (m *match) playerRemoved(p *Player)           {}
func (m *match) startFrame(p *Player) *proto.Frame { return nil }

func (r *Room) beginCountdown(now time.Time) {}
func (r *Room) endMatch(abort bool)          {}
func (r *Room) tickMatch(now time.Time)      {}
func (r *Room) input(m inputMsg)             {}
