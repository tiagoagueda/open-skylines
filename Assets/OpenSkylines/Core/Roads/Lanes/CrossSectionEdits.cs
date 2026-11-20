using System;
using OpenSkylines.Core.Networks;
using Unity.Mathematics;

namespace OpenSkylines.Core.Roads.Lanes
{
    /// <summary>Which side of a road, looking from its Start to its End.</summary>
    public enum RoadSide : byte
    {
        Left,
        Right,
        Both,
    }

    /// <summary>
    /// Composable changes to a cross-section, after A/B Street's lane editing:
    /// the road tool applies them to a preset before building, and the
    /// cross-section editor applies them to a built road in place. Every edit
    /// returns a new cross-section and leaves the input alone.
    /// </summary>
    public static class CrossSectionEdits
    {
        // ------------------------------------------------------------ single lanes

        public static CrossSection AddLane(this CrossSection section, int index, LaneSpec lane)
        {
            CrossSection copy = section.Clone();
            copy.Lanes.Insert(Math.Clamp(index, 0, copy.Lanes.Count), lane);
            return copy;
        }

        public static CrossSection RemoveLane(this CrossSection section, int index)
        {
            CrossSection copy = section.Clone();
            if (index >= 0 && index < copy.Lanes.Count && copy.Lanes.Count > 1)
            {
                copy.Lanes.RemoveAt(index);
            }

            return copy;
        }

        public static CrossSection SetLaneType(this CrossSection section, int index, LaneType type)
        {
            return Change(section, index, lane =>
            {
                lane.Type = type;
                lane.Width = Math.Max(lane.Width, type.MinWidth());
                if (!type.IsForMovingVehicles() && type != LaneType.Parking)
                {
                    lane.Turns = TurnMask.None;
                }

                if ((type.IsForMovingVehicles() || type == LaneType.Parking) && lane.Direction == LaneDirection.Both)
                {
                    lane.Direction = section.LaneOffset(index) < 0f ? LaneDirection.Backward : LaneDirection.Forward;
                }

                return lane;
            });
        }

        public static CrossSection SetDirection(this CrossSection section, int index, LaneDirection direction) =>
            Change(section, index, lane =>
            {
                lane.Direction = direction;
                return lane;
            });

        public static CrossSection SetWidth(this CrossSection section, int index, float width) =>
            Change(section, index, lane =>
            {
                lane.Width = Math.Max(width, lane.Type.MinWidth());
                return lane;
            });

        public static CrossSection SetSurface(this CrossSection section, int index, Surface surface) =>
            Change(section, index, lane =>
            {
                lane.Surface = surface;
                return lane;
            });

        public static CrossSection SetTurns(this CrossSection section, int index, TurnMask turns) =>
            Change(section, index, lane =>
            {
                lane.Turns = turns;
                return lane;
            });

        static CrossSection Change(CrossSection section, int index, Func<LaneSpec, LaneSpec> change)
        {
            CrossSection copy = section.Clone();
            if (index >= 0 && index < copy.Lanes.Count)
            {
                copy.Lanes[index] = change(copy.Lanes[index]);
            }

            return copy;
        }

        // ------------------------------------------------------------ whole road

        /// <summary>Every lane of a type gets the surface.</summary>
        public static CrossSection SetSurface(this CrossSection section, LaneType type, Surface surface)
        {
            CrossSection copy = section.Clone();
            for (int i = 0; i < copy.Lanes.Count; i++)
            {
                if (copy.Lanes[i].Type == type)
                {
                    LaneSpec lane = copy.Lanes[i];
                    lane.Surface = surface;
                    copy.Lanes[i] = lane;
                }
            }

            return copy;
        }

        public static CrossSection WithSpeedLimit(this CrossSection section, float metresPerSecond)
        {
            CrossSection copy = section.Clone();
            copy.SpeedLimit = metresPerSecond;
            return copy;
        }

        /// <summary>Adds or removes the outermost sidewalks.</summary>
        public static CrossSection WithSidewalks(this CrossSection section, RoadSide side, bool on, float width = 0f)
        {
            CrossSection copy = section.Clone();
            foreach (bool right in Sides(side))
            {
                int edge = right ? copy.Lanes.Count - 1 : 0;
                bool has = copy.Lanes.Count > 0 && copy.Lanes[edge].Type == LaneType.Sidewalk;
                if (on && !has)
                {
                    copy.Lanes.Insert(right ? copy.Lanes.Count : 0, new LaneSpec(LaneType.Sidewalk, LaneDirection.Both, width));
                }
                else if (!on && has && copy.Lanes.Count > 1)
                {
                    copy.Lanes.RemoveAt(edge);
                }
            }

            return copy;
        }

        /// <summary>Adds or removes kerbside parking, just inside the sidewalk (and any planting or bike lane).</summary>
        public static CrossSection WithParking(this CrossSection section, RoadSide side, bool on) =>
            WithKerbLane(section, side, on, LaneType.Parking);

        /// <summary>Adds or removes a cycle lane on the kerb side of the carriageway.</summary>
        public static CrossSection WithBikeLanes(this CrossSection section, RoadSide side, bool on) =>
            WithKerbLane(section, side, on, LaneType.Biking);

        static CrossSection WithKerbLane(CrossSection section, RoadSide side, bool on, LaneType type)
        {
            CrossSection copy = section.Clone();
            foreach (bool right in Sides(side))
            {
                int existing = FindOnSide(copy, type, right);
                if (!on)
                {
                    if (existing >= 0)
                    {
                        copy.Lanes.RemoveAt(existing);
                    }

                    continue;
                }

                if (existing >= 0)
                {
                    continue;
                }

                // Insert between the outer strips (sidewalk, planting, buffer, median edge) and the carriageway.
                int at = OuterEdgeIndex(copy, right);
                LaneDirection direction = NearestTravelDirection(copy, at, right);
                copy.Lanes.Insert(at, new LaneSpec(type, direction));
            }

            return copy;
        }

        /// <summary>Adds a raised median in the middle of a two-way road, planted with trees or not, or removes it.</summary>
        public static CrossSection WithMedian(this CrossSection section, bool on, float width = 2f, bool trees = true)
        {
            CrossSection copy = section.Clone();
            int median = copy.Lanes.FindIndex(l => l.Type == LaneType.Median);
            if (!on)
            {
                if (median >= 0)
                {
                    copy.Lanes.RemoveAt(median);
                }

                return copy;
            }

            LaneSpec spec = new LaneSpec(LaneType.Median, LaneDirection.Both, width, trees ? Surface.Grass : Surface.Concrete);
            if (median >= 0)
            {
                copy.Lanes[median] = spec;
                return copy;
            }

            // Between the last backward and the first forward vehicle lane.
            int split = -1;
            for (int i = 0; i < copy.Lanes.Count; i++)
            {
                if (copy.Lanes[i].Type.IsForMovingVehicles() && copy.Lanes[i].Direction == LaneDirection.Forward)
                {
                    split = i;
                    break;
                }
            }

            if (split <= 0)
            {
                return copy;
            }

            // A shared turn lane makes way for the median.
            if (copy.Lanes[split - 1].Type == LaneType.SharedLeftTurn)
            {
                copy.Lanes.RemoveAt(--split);
            }

            copy.Lanes.Insert(split, spec);
            return copy;
        }

        /// <summary>Every strip at its type's minimum width (narrow) or its default width (full).</summary>
        public static CrossSection Narrow(this CrossSection section, bool narrow)
        {
            CrossSection copy = section.Clone();
            for (int i = 0; i < copy.Lanes.Count; i++)
            {
                LaneSpec lane = copy.Lanes[i];
                lane.Width = narrow ? NarrowWidth(lane.Type) : lane.Type.DefaultWidth();
                copy.Lanes[i] = lane;
            }

            return copy;
        }

        /// <summary>Narrow but comfortable: what old town streets get.</summary>
        static float NarrowWidth(LaneType type) => type switch
        {
            LaneType.Driving => 3.0f,
            LaneType.Sidewalk => 1.5f,
            LaneType.Parking => 2.0f,
            LaneType.Biking => 1.2f,
            _ => type.MinWidth(),
        };

        /// <summary>
        /// Lays a utility line under the road, or takes it out. It goes at its kind's
        /// usual depth, under the sidewalk on its usual side (the middle of the road
        /// for sewers), whatever the road's width. One line per kind.
        /// </summary>
        public static CrossSection WithModule(this CrossSection section, UtilityKind kind, bool on, ushort rating = 0)
        {
            CrossSection copy = section.Clone();
            copy.Modules.RemoveAll(m => m.Kind == kind);
            if (!on || kind == UtilityKind.None)
            {
                return copy;
            }

            float usual = UndergroundModuleDefaults.Offset(kind);
            float offset = 0f;
            if (math.abs(usual) > 0.01f)
            {
                bool right = usual > 0f;
                int sidewalk = -1;
                for (int i = 0; i < copy.Lanes.Count; i++)
                {
                    int k = right ? copy.Lanes.Count - 1 - i : i;
                    if (copy.Lanes[k].Type.IsWalkable() || copy.Lanes[k].Type == LaneType.Planting)
                    {
                        sidewalk = k;
                        break;
                    }
                }

                // Under the outermost sidewalk; on roads without one, just inside the edge.
                float magnitude = sidewalk >= 0
                    ? math.abs(copy.LaneOffset(sidewalk))
                    : math.max(0f, copy.HalfWidth - 0.75f);
                // Keep lines of different kinds on the same side apart, as the usual offsets do.
                float spread = math.abs(usual) - 4.5f;
                magnitude = math.clamp(magnitude + spread, 0f, copy.HalfWidth - 0.2f);
                offset = right ? magnitude : -magnitude;
            }

            copy.Modules.Add(new UndergroundModule(kind, rating, offset, UndergroundModuleDefaults.Depth(kind)));
            return copy;
        }

        // ------------------------------------------------------------ helpers

        static bool[] Sides(RoadSide side) => side switch
        {
            RoadSide.Left => new[] { false },
            RoadSide.Right => new[] { true },
            _ => new[] { false, true },
        };

        static bool IsOuterStrip(LaneType type) =>
            type == LaneType.Sidewalk || type == LaneType.Planting || type == LaneType.Shoulder || type == LaneType.Buffer;

        /// <summary>Index where a kerb lane goes on that side: just inside the outer strips.</summary>
        static int OuterEdgeIndex(CrossSection section, bool right)
        {
            if (right)
            {
                int i = section.Lanes.Count;
                while (i > 0 && IsOuterStrip(section.Lanes[i - 1].Type))
                {
                    i--;
                }

                return i;
            }

            int k = 0;
            while (k < section.Lanes.Count && IsOuterStrip(section.Lanes[k].Type))
            {
                k++;
            }

            return k;
        }

        /// <summary>Lane of a type in the half of the road on that side, the outermost one; -1 if none.</summary>
        static int FindOnSide(CrossSection section, LaneType type, bool right)
        {
            if (right)
            {
                for (int i = section.Lanes.Count - 1; i >= 0; i--)
                {
                    if (section.Lanes[i].Type == type && section.LaneOffset(i) > 0f)
                    {
                        return i;
                    }
                }

                return -1;
            }

            for (int i = 0; i < section.Lanes.Count; i++)
            {
                if (section.Lanes[i].Type == type && section.LaneOffset(i) < 0f)
                {
                    return i;
                }
            }

            return -1;
        }

        /// <summary>Direction of the nearest vehicle lane, so parking and cycle lanes run with the traffic beside them.</summary>
        static LaneDirection NearestTravelDirection(CrossSection section, int at, bool right)
        {
            if (right)
            {
                for (int i = at - 1; i >= 0; i--)
                {
                    if (section.Lanes[i].Type.IsForMovingVehicles())
                    {
                        return section.Lanes[i].Direction;
                    }
                }
            }
            else
            {
                for (int i = at; i < section.Lanes.Count; i++)
                {
                    if (section.Lanes[i].Type.IsForMovingVehicles())
                    {
                        return section.Lanes[i].Direction;
                    }
                }
            }

            return right ? LaneDirection.Forward : LaneDirection.Backward;
        }
    }
}
