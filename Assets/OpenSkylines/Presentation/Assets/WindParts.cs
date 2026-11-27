using System;
using System.Collections.Generic;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Sky;
using UnityEngine;

namespace OpenSkylines.Presentation.Assets
{
    /// <summary>
    /// Parts that move with the wind (issue #383): an asset declares them in
    /// asset.toml as <c>parts = ["flag:wind", "rotor:wind"]</c> and names its
    /// glTF nodes so. Unlike the movers of <see cref="AnimatedParts.Register"/>
    /// these need the wind's direction in the part's own axes, so
    /// <see cref="AssetModels"/> asks here first, with the instance's world
    /// matrix, for every part driven by <c>wind</c>; any other wind part (a
    /// tree's crown) goes on to <see cref="AnimatedParts"/>, and so does one
    /// whose name a view has registered a mover for.
    ///
    /// <para>Parts are made as if the wind blew from the model's front (+Z,
    /// glTF): a vane's arrow and a rotor's face point +Z, a flag and a
    /// windsock stream towards -Z from their node's origin (the pole, the
    /// ring). A turbine's rotor and nacelle and a windmill's sails and cap turn
    /// into the wind about the model's vertical axis through its origin (the
    /// tower stands there); a vane, a windsock and a flag turn about their
    /// own origin.</para>
    ///
    /// <para>The wind is <see cref="WindField.Now"/>; its direction eases over
    /// a few seconds of the movement clock and the strength is the pose's
    /// <c>wind</c> driver. Phases (a rotor's angle, a flag's flapping) are
    /// summed frame by frame from the movement clock, so a change of wind
    /// never jumps a blade; each instance is offset by where it stands.
    /// Presentation only: nothing here is saved or feeds back into the
    /// simulation.</para>
    /// </summary>
    public static class WindParts
    {
        /// <summary>How a wind part moves.</summary>
        public enum Kind : byte
        {
            None,

            /// <summary><c>vane</c>, <c>weathervane</c>: points into the wind.</summary>
            Vane,

            /// <summary><c>windsock</c>: trails downwind, hanging in a calm, straight out in a fresh breeze.</summary>
            Windsock,

            /// <summary><c>flag</c>, <c>banner</c>, <c>pennant</c>: like a windsock, and flapping.</summary>
            Flag,

            /// <summary><c>awning</c>: rippling up and down about its hinge (X).</summary>
            Awning,

            /// <summary><c>sail</c>: a boat's or a shade sail, luffing about its mast (Y).</summary>
            Sail,

            /// <summary><c>rotor</c>, <c>blades</c>: a wind turbine's, facing the wind and turning by the wind at its hub (none in a calm or a storm).</summary>
            Turbine,

            /// <summary><c>sails</c>: a windmill's, facing the wind and turning, furled in a gale.</summary>
            MillSails,

            /// <summary><c>nacelle</c>, <c>cap</c>: a turbine's or a windmill's head, turned into the wind.</summary>
            Head,
        }

        static readonly (string stem, Kind kind)[] s_Stems =
        {
            ("weathervane", Kind.Vane), ("vane", Kind.Vane),
            ("windsock", Kind.Windsock),
            ("flag", Kind.Flag), ("banner", Kind.Flag), ("pennant", Kind.Flag),
            ("awning", Kind.Awning), ("sail", Kind.Sail),
            ("rotor", Kind.Turbine), ("blades", Kind.Turbine),
            ("sails", Kind.MillSails),
            ("nacelle", Kind.Head), ("cap", Kind.Head),
        };

        static readonly Dictionary<string, Kind> s_Kinds = new Dictionary<string, Kind>(StringComparer.Ordinal);

        /// <summary>Seconds of the movement clock the wind's direction and strength take to settle after a change.</summary>
        const float EaseSeconds = 4f;

        static bool s_Started;
        static double s_LastSeconds;
        static float s_Strength, s_FromDegrees;
        static double s_TurbineTurns, s_SailTurns, s_FlutterTurns;

        /// <summary>How a part of this name moves in the wind; None for a name that is not a wind part.</summary>
        public static Kind KindOf(string node)
        {
            if (string.IsNullOrEmpty(node)) return Kind.None;
            if (s_Kinds.TryGetValue(node, out Kind k)) return k;
            k = Kind.None;
            foreach ((string stem, Kind kind) in s_Stems)
            {
                if (AssetAnimation.NodeMatches(node, stem))
                {
                    k = kind;
                    break;
                }
            }

            s_Kinds[node] = k;
            return k;
        }

        /// <summary>
        /// The part's own transform about its node's origin for a part driven
        /// by <c>wind</c>; false for one this does not move (another name, or a
        /// name a view registered with <see cref="AnimatedParts.Register"/>).
        /// <paramref name="world"/> is the instance's model-to-world matrix.
        /// </summary>
        public static bool TryMove(in AssetModel.Part part, in ModelPose pose, in Matrix4x4 world, out Matrix4x4 move)
        {
            move = Matrix4x4.identity;
            if (part.Driver != AnimationDriver.Wind) return false;
            Kind kind = KindOf(part.Node);
            if (kind == Kind.None || AnimatedParts.TryGetMover(part.Node, out _)) return false;

            Advance(pose.Drivers.Seconds, pose.Drivers.Wind);
            double a = WindRad();
            var upwind = new Vector3((float)Math.Sin(a), 0f, (float)Math.Cos(a));
            float offset = Offset(world);
            float strength = s_Strength;
            float flutter = WindField.FlutterDegrees(s_FlutterTurns + offset, strength);

            switch (kind)
            {
                case Kind.Vane:
                    move = Matrix4x4.Rotate(Quaternion.Euler(0f, YawIn(world * part.Local, upwind) + 0.15f * flutter, 0f));
                    return true;
                case Kind.Windsock:
                case Kind.Flag:
                {
                    // Streams downwind (-Z) when the +Z side faces upwind; hangs down in a calm.
                    float droop = -80f * (1f - WindField.FlagLift(strength));
                    float swing = kind == Kind.Flag ? flutter : 0.4f * flutter;
                    move = Matrix4x4.Rotate(Quaternion.Euler(0f, YawIn(world * part.Local, upwind) + swing, 0f) * Quaternion.Euler(droop, 0f, 0f));
                    return true;
                }
                case Kind.Awning:
                    move = Matrix4x4.Rotate(Quaternion.Euler(0.25f * flutter, 0f, 0f));
                    return true;
                case Kind.Sail:
                    move = Matrix4x4.Rotate(Quaternion.Euler(0f, 0.3f * flutter, 0f));
                    return true;
                case Kind.Turbine:
                case Kind.MillSails:
                case Kind.Head:
                {
                    // Turn the part about the model's vertical through its origin (the tower), then spin it about its own Z (the shaft).
                    float yaw = YawIn(world, upwind);
                    Matrix4x4 local = part.Local;
                    move = local.inverse * Matrix4x4.Rotate(Quaternion.Euler(0f, yaw, 0f)) * local;
                    if (kind != Kind.Head)
                    {
                        double turns = (kind == Kind.Turbine ? s_TurbineTurns : s_SailTurns) + offset;
                        float degrees = (float)((turns - Math.Floor(turns)) * 360.0);
                        move *= Matrix4x4.Rotate(Quaternion.Euler(0f, 0f, degrees));
                    }

                    return true;
                }
                default:
                    return false;
            }
        }

        /// <summary>The wind direction in radians as the parts see it now, eased (clockwise from north: X east, Z north).</summary>
        static double WindRad() => s_FromDegrees * Math.PI / 180.0;

        /// <summary>The turn about +Y that brings the frame's +Z to face <paramref name="worldDirection"/>, degrees.</summary>
        static float YawIn(in Matrix4x4 frame, Vector3 worldDirection)
        {
            Vector3 d = frame.inverse.MultiplyVector(worldDirection);
            return WindField.YawTowards(d.x, d.z);
        }

        /// <summary>A fixed phase per instance from where it stands, 0 to 1, so a wind farm's rotors do not turn in step.</summary>
        static float Offset(in Matrix4x4 world)
        {
            float h = Mathf.Sin(world.m03 * 12.9898f + world.m23 * 78.233f) * 43758.547f;
            return h - Mathf.Floor(h);
        }

        /// <summary>Moves the shared wind state on to the movement clock's <paramref name="seconds"/>, once a frame.</summary>
        static void Advance(double seconds, float strength)
        {
            if (s_Started && seconds == s_LastSeconds) return;
            WindSample now = WindField.Now(seconds);
            double dt = seconds - s_LastSeconds;
            if (!s_Started || dt < 0.0 || dt > 2.0)
            {
                // A new game, a load, or a jump of the clock: settle at once, keep the phases.
                s_Started = true;
                s_Strength = strength;
                s_FromDegrees = now.FromDegrees;
                dt = 0.0;
            }
            else
            {
                float k = 1f - (float)Math.Exp(-dt / EaseSeconds);
                s_Strength += (strength - s_Strength) * k;
                s_FromDegrees = Astronomy.Wrap360Float(s_FromDegrees + Mathf.DeltaAngle(s_FromDegrees, now.FromDegrees) * k);
            }

            s_LastSeconds = seconds;
            float speed = s_Strength * WindField.GaleSpeed;
            s_TurbineTurns = Wrap(s_TurbineTurns + dt * WindField.TurbineRpm(WindField.HubSpeed(speed)) / 60.0);
            s_SailTurns = Wrap(s_SailTurns + dt * WindField.SailRpm(s_Strength) / 60.0);
            s_FlutterTurns = Wrap(s_FlutterTurns + dt * WindField.FlutterHz(s_Strength));
        }

        static double Wrap(double turns) => turns - Math.Floor(turns);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Started = false;
            s_LastSeconds = 0;
            s_Strength = s_FromDegrees = 0f;
            s_TurbineTurns = s_SailTurns = s_FlutterTurns = 0;
            s_Kinds.Clear();
        }
    }
}
