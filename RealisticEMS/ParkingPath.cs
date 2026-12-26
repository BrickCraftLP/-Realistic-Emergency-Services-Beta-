using Colossal.Mathematics;
using System.Collections.Generic;
using Unity.Mathematics;
using Transform = Game.Objects.Transform;

namespace RealisticEMS
{
    /// <summary>
    /// Way of a vehicle between its lane and a place beside the road (SidewalkParkingSystem) that touches nothing standing
    /// there: along the lane or the sidewalk up to a gap (driveway, free parking space, end of the row at a junction), across
    /// there, and on. Geometry only. "u" is metres along the lane, "side" (x metres to the right, y metres up) from it, both of the rear axle.
    /// </summary>
    internal static class ParkingPath
    {
        /// <summary>Ground footprint. Soft: a lamp post, sign or tree, driven past only if there is no other way.</summary>
        public struct Box { public float3 Pos; public float2 Fwd; public float HalfWidth, HalfLength; public bool Soft, Lot; }

        /// <summary>Point and direction <paramref name="u"/> metres along the lane.</summary>
        public delegate void Line(float u, out float3 pos, out float3 dir);

        public static Box Body(Transform t, float width, float length, bool soft = false) => new Box
        {
            Pos = t.m_Position, Fwd = math.normalizesafe(math.forward(t.m_Rotation).xz, new float2(0f, 1f)), HalfWidth = width * 0.5f, HalfLength = length * 0.5f, Soft = soft,
        };

        public static bool Hits(in Box a, in Box b)
        {
            float2 d = b.Pos.xz - a.Pos.xz;
            float reach = a.HalfWidth + a.HalfLength + b.HalfWidth + b.HalfLength;
            if (math.lengthsq(d) > reach * reach || math.abs(b.Pos.y - a.Pos.y) > 4f) return false;
            float c = math.abs(math.dot(a.Fwd, b.Fwd)), s = math.abs(a.Fwd.x * b.Fwd.y - a.Fwd.y * b.Fwd.x);
            float Across(float2 fwd) => math.abs(d.x * fwd.y - d.y * fwd.x);
            return math.abs(math.dot(d, a.Fwd)) < a.HalfLength + b.HalfLength * c + b.HalfWidth * s
                && Across(a.Fwd) < a.HalfWidth + b.HalfLength * s + b.HalfWidth * c
                && math.abs(math.dot(d, b.Fwd)) < b.HalfLength + a.HalfLength * c + a.HalfWidth * s
                && Across(b.Fwd) < b.HalfWidth + a.HalfLength * s + a.HalfWidth * c;
        }

        public static bool Free(in Box body, List<Box> boxes)
        {
            foreach (var b in boxes) if (Hits(body, b)) return false;
            return true;
        }

        public static float3 Right(float3 dir) => math.normalizesafe(new float3(dir.z, 0f, -dir.x));

        /// <summary>The vehicle with its rear axle at u, going from side <paramref name="a"/> to <paramref name="b"/> between turn and turn + over.</summary>
        public static Transform PoseOn(Line line, float u, float2 a, float2 b, float turn, float over, float axle)
        {
            line(u, out var p, out var dir);
            float k = math.saturate((u - turn) / over);
            float2 side = math.lerp(a, b, k * k * (3f - 2f * k));
            var right = Right(dir);
            float3 heading = math.normalizesafe(math.normalizesafe(dir) + right * ((b.x - a.x) * 6f * k * (1f - k) / over), new float3(0, 0, 1));
            return new Transform(p + right * side.x + new float3(0, side.y, 0) + heading * axle, quaternion.LookRotationSafe(heading, math.up()));
        }

        /// <summary>Nothing touched from rear axle position u0 to u1.</summary>
        private static bool Clear(Line line, float u0, float u1, float2 a, float2 b, float turn, float over, float axle, float width, float length, List<Box> boxes)
        {
            int n = (int)math.ceil(math.abs(u1 - u0)) + 1;
            for (int i = 0; i <= n; i++)
                if (!Free(Body(PoseOn(line, math.lerp(u0, u1, i / (float)n), a, b, turn, over, axle), width, length), boxes)) return false;
            return true;
        }

        private static readonly float[] Turns = { 2.5f, 1.9f, 1.4f }; // metres along per metre across: gentle first, the last fits through one free parking space
        private const float Step = 2f; // metres between the gaps tried

        /// <summary>
        /// From side <paramref name="a"/> onto the lane through the next gap ahead of u0. It stays beside the road up to
        /// <paramref name="run"/> at most (the sidewalk ends) and is on the lane before <paramref name="end"/>.
        /// </summary>
        public static bool Out(Line line, float u0, float run, float end, float2 a, float axle, float width, float length, List<Box> boxes, out float turn, out float over)
        {
            over = 0f;
            for (turn = u0; turn <= run; turn += Step)
            {
                if (turn > u0 && !Clear(line, turn - Step, turn, a, a, 0f, 1f, axle, width, length, boxes)) return false; // no further this way
                foreach (float f in Turns)
                {
                    over = math.max(6f, math.abs(a.x) * f);
                    if (turn + over + axle + length * 0.5f <= end && Clear(line, turn, turn + over, a, float2.zero, turn, over, axle, width, length, boxes)) return true;
                }
            }
            return false;
        }

        /// <summary>From the lane at u0 to side <paramref name="b"/> at u1, through the gap nearest to it.</summary>
        public static bool In(Line line, float u0, float u1, float2 b, float axle, float width, float length, List<Box> boxes, out float turn, out float over)
        {
            turn = over = 0f;
            float lane = u0; // the lane is free up to there
            while (lane < u1 && Clear(line, lane, lane + 1f, float2.zero, float2.zero, 0f, 1f, axle, width, length, boxes)) lane += 1f;
            for (float there = u1; there > u0; there -= Step)
            {
                if (there < u1 && !Clear(line, there, there + Step, b, b, 0f, 1f, axle, width, length, boxes)) return false;
                foreach (float f in Turns)
                {
                    over = math.max(6f, math.abs(b.x) * f);
                    turn = there - over;
                    if (turn >= u0 && turn <= lane && Clear(line, turn, there, float2.zero, b, turn, over, axle, width, length, boxes)) return true;
                }
            }
            return false;
        }

        /// <summary>
        /// The poses of that way, every half metre. The vehicle never stands exactly as computed: what it is off by at
        /// <paramref name="from"/> and <paramref name="to"/> is evened out over a few metres.
        /// </summary>
        public static Transform[] Poses(Line line, float u0, float u1, float2 a, float2 b, float turn, float over, float axle, Transform? from, Transform? to)
        {
            int n = math.max(2, (int)math.ceil(math.abs(u1 - u0) * 2f) + 1);
            var poses = new Transform[n];
            for (int i = 0; i < n; i++) poses[i] = PoseOn(line, math.lerp(u0, u1, i / (n - 1f)), a, b, turn, over, axle);
            int ease = math.min(8, n - 1);
            void Even(Transform? wanted, int at, int step)
            {
                if (!(wanted is Transform w)) return;
                float3 off = w.m_Position - poses[at].m_Position;
                var twist = math.mul(w.m_Rotation, math.inverse(poses[at].m_Rotation));
                for (int i = 0; i < ease; i++)
                {
                    float k = 1f - math.smoothstep(0f, 1f, i / (float)ease);
                    ref var p = ref poses[at + i * step];
                    p = new Transform(p.m_Position + off * k, math.mul(math.slerp(quaternion.identity, twist, k), p.m_Rotation));
                }
            }
            Even(from, 0, 1);
            Even(to, n - 1, -1);
            return poses;
        }

        /// <summary>Between two of the poses; <paramref name="x"/> 0 to 1 is the whole way.</summary>
        public static Transform At(Transform[] poses, float x)
        {
            float f = math.saturate(x) * (poses.Length - 1);
            int i = math.min((int)f, poses.Length - 2);
            return new Transform(math.lerp(poses[i].m_Position, poses[i + 1].m_Position, f - i), math.slerp(poses[i].m_Rotation, poses[i + 1].m_Rotation, f - i));
        }

        public static void SelfCheck()
        {
            void Expect(bool ok, string what) { if (!ok) throw new System.Exception("ParkingPath self-check failed: " + what); }
            const float axle = 1.8f, width = 2.2f, length = 6f;
            Transform Pose(float x, float z, float degrees = 0f) => new Transform(new float3(x, 0, z), quaternion.RotateY(math.radians(degrees)));
            Expect(Hits(Body(Pose(0, 0), 2f, 5f), Body(Pose(1.9f, 4f), 2f, 5f)) && !Hits(Body(Pose(0, 0), 2f, 5f), Body(Pose(2.1f, 4f), 2f, 5f))
                && !Hits(Body(Pose(0, 0), 2f, 5f), Body(Pose(3f, 3.6f, 45f), 2f, 2f)) && Hits(Body(Pose(0, 0), 2f, 5f), Body(Pose(2f, 0f, 90f), 2f, 5f)), "footprints");

            // A lane along +z, straight or bending; cars parked 2.6 m right of it in every place but one; the vehicle stands on the sidewalk, 5 m right.
            foreach (float bend in new[] { 0f, 0.004f, -0.004f })
            {
                Line line = (float u, out float3 pos, out float3 dir) => { pos = new float3(bend * u * u, 0, u); dir = math.normalize(new float3(2f * bend * u, 0, 1)); };
                Transform Beside(float u, float x) { line(u, out var p, out var d); return new Transform(p + Right(d) * x, quaternion.LookRotationSafe(d, math.up())); }
                foreach (int gap in new[] { -1, 0, 4, 7 })
                {
                    var cars = new List<Box>();
                    for (int i = -2; i < 10; i++) if (i != gap) cars.Add(Body(Beside(20f + i * 6f, 2.6f), 1.9f, 4.6f)); // the row ends at 74 m
                    var side = new float2(5f, 0.15f);
                    float start = gap == 0 ? 12f : 20f; // a gap right beside it: reversed first (WayOut)
                    var from = PoseOn(line, start, side, side, 0f, 1f, axle);
                    Expect(Out(line, start, 80f, 110f, side, axle, width, length, cars, out float turn, out float over), $"a way out, gap {gap} bend {bend}");
                    float row = gap < 0 ? 74f : 20f + gap * 6f;
                    Expect(turn > row - 14f && turn < row + 6f, $"leaves at the gap {gap}, not at {turn}");
                    Check(Poses(line, start, turn + over, side, float2.zero, turn, over, axle, from, null), from, PoseOn(line, turn + over, 0f, 0f, 0f, 1f, axle), cars, "out");
                    if (gap != 4) continue; // the others are behind it or right beside the spot
                    var spot = PoseOn(line, 62f, side, side, 0f, 1f, axle);
                    var stop = PoseOn(line, 5f, 0f, 0f, 0f, 1f, axle); stop.m_Position.x -= 0.3f;
                    Expect(In(line, 5f, 62f, side, axle, width, length, cars, out turn, out over), $"a way in, gap {gap} bend {bend}");
                    Check(Poses(line, 5f, 62f, float2.zero, side, turn, over, axle, stop, spot), stop, spot, cars, "in");
                }
                // A closed row up to the end of the sidewalk: no way, rather than through the cars.
                var closed = new List<Box>();
                for (int i = -2; i < 20; i++) closed.Add(Body(Beside(20f + i * 6f, 2.6f), 1.9f, 4.6f));
                Expect(!Out(line, 20f, 80f, 110f, new float2(5f, 0f), axle, width, length, closed, out _, out _) && !In(line, 5f, 62f, new float2(5f, 0f), axle, width, length, closed, out _, out _), "closed row");
            }

            void Check(Transform[] poses, Transform from, Transform to, List<Box> cars, string what)
            {
                Expect(math.distance(At(poses, 0f).m_Position, from.m_Position) < 0.01f && math.distance(At(poses, 1f).m_Position, to.m_Position) < 0.01f, what + ": starts and arrives");
                var prev = At(poses, 0f);
                for (int i = 1; i <= 1000; i++)
                {
                    var p = At(poses, i / 1000f);
                    Expect(Free(Body(p, width, length), cars), $"{what}: touches a car at {p.m_Position}");
                    Expect(math.distance(p.m_Position, prev.m_Position) < 0.3f && math.dot(math.forward(p.m_Rotation), math.forward(prev.m_Rotation)) > 0.99f, what + ": jumps");
                    prev = p;
                }
            }
        }
    }
}
