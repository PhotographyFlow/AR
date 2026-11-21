using NUnit.Framework;
using UnityEngine;
using GhostLap;

namespace GhostLap.Tests
{
    static class TestTrackFactory
    {
        public static TrackCenterline Circle(float radius, int count)
        {
            var so = ScriptableObject.CreateInstance<TrackCenterline>();
            so.points = new Vector3[count];
            so.curvature = new float[count];
            for (int i = 0; i < count; i++)
            {
                float a = (float)i / count * Mathf.PI * 2f;
                so.points[i] = new Vector3(Mathf.Cos(a) * radius, 0f, Mathf.Sin(a) * radius);
                so.curvature[i] = 1f / radius;
            }
            so.totalLength = 2f * Mathf.PI * radius;
            return so;
        }

        public static TrackCenterline StraightThenHairpin(float hairpinRadius = 60f)
        {
            int straight = 600, hair = 150;
            int n = straight + hair;
            var so = ScriptableObject.CreateInstance<TrackCenterline>();
            so.points = new Vector3[n];
            so.curvature = new float[n];
            float x = 0f;
            for (int i = 0; i < straight; i++) { so.points[i] = new Vector3(x, 0f, 0f); so.curvature[i] = 0f; x += 8f; }
            // 180° hairpin
            float r = hairpinRadius;
            float px = so.points[straight - 1].x;
            for (int i = 0; i < hair; i++)
            {
                float a = Mathf.PI * 0.5f + (float)i / hair * Mathf.PI;
                so.points[straight + i] = new Vector3(px + Mathf.Cos(a) * r, 0f, Mathf.Sin(a) * r);
                so.curvature[straight + i] = 1f / r;
            }
            so.totalLength = straight * 8f + Mathf.PI * r;
            return so;
        }
    }

    public class TelemetryTests
    {
        [Test]
        public void LapTime_CalibratesToTarget()
        {
            var track = TestTrackFactory.Circle(100f, 800);
            var clip = TelemetryBuilder.Build(track, 15.0f);
            Assert.AreEqual(15.0f, clip.lapTime, 0.06f, "calibrated lap time must hit the historical target");
        }

        [Test]
        public void LapTime_RespectsCornerSpeedLimit()
        {
            var track = TestTrackFactory.Circle(100f, 800);
            var clip = TelemetryBuilder.Build(track, 15.0f);
            float vLimit = Mathf.Sqrt(21f / 0.01f); // sqrt(aLatMax / k), k = 1/100
            float maxV = 0f;
            for (int i = 0; i < clip.v.Length; i++) maxV = Mathf.Max(maxV, clip.v[i]);
            Assert.LessOrEqual(maxV, vLimit + 1.0f, "corner speed limit must be respected (aLat ~2.1g)");
        }

        [Test]
        public void Hairpin_ForcesHeavyBraking()
        {
            // tight 12 m hairpin: limit speed sqrt(21/0.0833) ≈ 15.9 m/s (1st-gear range)
            var track = TestTrackFactory.StraightThenHairpin(12f);
            var clip = TelemetryBuilder.Build(track, 118f);
            float minV = float.MaxValue;
            for (int i = 0; i < clip.v.Length; i++) minV = Mathf.Min(minV, clip.v[i]);
            Assert.LessOrEqual(minV, 17f, "hairpin apex speed must drop to low gear range");
            Assert.GreaterOrEqual(minV, 1f, "speed must stay positive");
        }

        [Test]
        public void ArcLength_IsMonotonic()
        {
            var track = TestTrackFactory.StraightThenHairpin();
            var clip = TelemetryBuilder.Build(track, 42f);
            for (int i = 1; i < clip.s.Length; i++)
                Assert.GreaterOrEqual(clip.s[i], clip.s[i - 1] - 1e-3f, "arc length must be monotonic");
            Assert.Greater(clip.s[clip.s.Length - 1], 0f);
        }

        [Test]
        public void TimeAtS_InverseMatchesSample()
        {
            var track = TestTrackFactory.StraightThenHairpin();
            var clip = TelemetryBuilder.Build(track, 42f);
            for (float frac = 0.1f; frac < 1.0f; frac += 0.2f)
            {
                float s = frac * clip.s[clip.s.Length - 1];
                float t = clip.TimeAtS(s);
                clip.Sample(t, out float sBack, out _, out _, out _);
                Assert.AreEqual(s, sBack, 3.0f, "TimeAtS/Sample must round-trip");
            }
        }
    }

    public class TrackCenterlineTests
    {
        [Test]
        public void GetPosition_WrapsAndStaysOnCircle()
        {
            var track = TestTrackFactory.Circle(100f, 360);
            for (float s = -500f; s < track.totalLength * 2f; s += 17.3f)
            {
                Vector3 p = track.GetPosition(s);
                Assert.AreEqual(100f, new Vector2(p.x, p.z).magnitude, 1.0f);
            }
        }

        [Test]
        public void Tangent_IsUnitLength()
        {
            var track = TestTrackFactory.Circle(100f, 360);
            for (float s = 0f; s < track.totalLength; s += 13f)
                Assert.AreEqual(1f, track.GetTangent(s).magnitude, 0.01f);
        }
    }
}
