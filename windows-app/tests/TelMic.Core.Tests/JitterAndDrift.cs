using TelMic.Core;
using Xunit;

namespace TelMic.Core.Tests;

/// <summary>Symulacje jittera, strat i dryfu zegarów — lustro testów Python (test_jitter/test_drift).</summary>
public class JitterAndDrift
{
    private const int Step = 20 * 48; // 20 ms w próbkach 48 kHz

    [Fact]
    public void ConstantDelay_NoPlc()
    {
        var jb = new JitterBuffer(startDelayMs: 60);
        var ok = 0;
        long local = 0;
        for (var i = 0; i < 2000; i++)
        {
            long arrival = i * Step + (int)(50 / 1000.0 * 48000);
            jb.Push(i * 960L, new byte[] { 1 }, 0, arrival);
            local += Step;
            ok += jb.Tick(local).Count(f => f.Status == FrameStatus.Ok);
        }
        // osuszamy ogon
        for (var k = 0; k < 50 && jb.Buffered > 0; k++)
        {
            local += Step;
            ok += jb.Tick(local).Count(f => f.Status == FrameStatus.Ok);
        }
        Assert.Equal(2000, ok);
        Assert.Equal(0, jb.PlcCount);
        Assert.True(jb.Target <= 200 / 1000.0 * 48000 + 1);
    }

    [Fact]
    public void ReorderWithinWindow_NoPlc_InOrder()
    {
        var jb = new JitterBuffer(startDelayMs: 80);
        int[] order = { 3, 1, 0, 2, 4, 6, 5, 7, 9, 8, 11, 10, 12, 14, 13, 15, 17, 16, 18, 19 };
        foreach (var (slot, idx) in order.Select((v, i) => (i, v)))
        {
            long arrival = (int)(90 / 1000.0 * 48000) + slot * Step;
            jb.Push(idx * 960L, new byte[] { (byte)idx }, 0, arrival);
        }
        var played = new List<int>();
        long local = 0;
        for (var t = 0; t < 400 && played.Count < 20; t++)
        {
            local += Step;
            foreach (var f in jb.Tick(local))
                if (f.Status == FrameStatus.Ok) played.Add(f.Data![0]);
        }
        Assert.Equal(Enumerable.Range(0, 20).ToArray(), played.ToArray());
        Assert.Equal(0, jb.PlcCount);
    }

    [Fact]
    public void Loss_TriggersPlcAndFec()
    {
        var jb = new JitterBuffer(startDelayMs: 80);
        long local = 0;
        var dropped = new HashSet<int>();
        var plc = 0;
        for (var i = 0; i < 600; i++)
        {
            if (i % 37 == 13) { dropped.Add(i); continue; }
            long arrival = (int)(80 / 1000.0 * 48000) + i * Step;
            jb.Push(i * 960L, new byte[] { (byte)(i & 0xFF) }, 0, arrival);
            local += Step;
            plc += jb.Tick(local).Count(f => f.Status == FrameStatus.Plc);
        }
        for (var k = 0; k < 100 && jb.Buffered > 0; k++)
        {
            local += Step;
            plc += jb.Tick(local).Count(f => f.Status == FrameStatus.Plc);
        }
        Assert.Equal(dropped.Count, plc);
        Assert.True(jb.FecCount >= dropped.Count - 1);
    }

    [Fact]
    public void DtxMarker_CountedNotPlc()
    {
        var jb = new JitterBuffer(startDelayMs: 40);
        long local = 0;
        for (var i = 0; i < 200; i++)
        {
            byte flags = i % 10 == 0 ? Protocol.FlagDtx : (byte)0;
            long arrival = (int)(40 / 1000.0 * 48000) + i * Step;
            jb.Push(i * 960L, flags == 0 ? new byte[] { 1 } : Array.Empty<byte>(), flags, arrival);
            local += Step;
            jb.Tick(local);
        }
        Assert.Equal(20, jb.DtxCount);
    }

    [Fact]
    public void DriftController_Converges()
    {
        var d = 200e-6; // telefon 200 ppm szybszy
        var ctrl = new DriftController();
        double prodIntervalMs = 20.0 / (1 + d);
        for (var i = 0; i < 5000; i++)
        {
            long arrival = (long)(i * prodIntervalMs / 1000.0 * 48000);
            ctrl.Update(arrival);
        }
        var expected = 1.0 / (1.0 + d);
        Assert.True(Math.Abs(ctrl.Ratio - expected) < 1e-4, $"ratio={ctrl.Ratio}, oczekiwano {expected}");
    }

    private static (double Ring, bool Overflow, bool Underflow, double Ratio) Simulate(
        double driftPpm, bool useController, double hours = 2.0, double cap = 20.0)
    {
        const int sr = 48000;
        var d = driftPpm / 1e6;
        double prodIntervalMs = 20.0 / (1 + d);
        double totalMs = hours * 3600 * 1000;
        var ctrl = useController ? new DriftController() : null;
        double ratio = 1.0;
        double ring = cap / 2.0;
        double nextProd = 0, nextCons = 20.0;
        while (Math.Min(nextProd, nextCons) < totalMs)
        {
            if (nextProd <= nextCons)
            {
                long arrival = (long)(nextProd / 1000.0 * sr);
                if (ctrl is not null) ratio = ctrl.Update(arrival);
                ring += 1.0;
                nextProd += prodIntervalMs;
            }
            else
            {
                ring -= ctrl is not null ? 1.0 / ratio : 1.0;
                nextCons += 20.0;
            }
            if (ring < -0.001) return (ring, false, true, ratio);
            if (ring > cap + 0.001) return (ring, true, false, ratio);
        }
        return (ring, false, false, ratio);
    }

    [Fact]
    public void WithoutCompensation_Overflows()
    {
        var r = Simulate(300, useController: false);
        Assert.True(r.Overflow);
    }

    [Fact]
    public void WithCompensation_2HoursBounded()
    {
        foreach (var ppm in new[] { 100.0, 300.0, -150.0 })
        {
            var r = Simulate(ppm, useController: true);
            Assert.False(r.Overflow, $"ppm={ppm}: {r}");
            Assert.False(r.Underflow, $"ppm={ppm}: {r}");
            Assert.InRange(r.Ring, 1.0, 19.0);
        }
    }
}
