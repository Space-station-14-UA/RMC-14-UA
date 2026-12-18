using System.Numerics;
using Content.Shared._Mriya.Aircraft;
using Robust.Shared.Map;
using Robust.Shared.Timing;

namespace Content.Client._Mriya.Aircraft;

/// <summary>
/// Autocannon tracers. The server simulates the rounds; clients only get one event per round
/// and replay the same ballistics for drawing.
/// </summary>
public sealed class MRJetTracerSystem : EntitySystem
{
    [Dependency] private readonly IGameTiming _timing = default!;

    public readonly List<Tracer> Tracers = new();

    public readonly record struct Tracer(
        MapId Map,
        Vector2 Start,
        Vector2 Velocity,
        float Altitude,
        float VerticalSpeed,
        float Gravity,
        float Lifetime,
        TimeSpan Born);

    public override void Initialize()
    {
        base.Initialize();
        SubscribeNetworkEvent<MRJetGunShotEvent>(OnShot);
    }

    private void OnShot(MRJetGunShotEvent ev)
    {
        Tracers.Add(new Tracer(ev.Map, ev.Start, ev.Velocity, ev.Altitude, ev.VerticalSpeed, ev.Gravity, ev.Lifetime,
            _timing.RealTime));
    }

    public override void FrameUpdate(float frameTime)
    {
        var now = _timing.RealTime;
        Tracers.RemoveAll(t => (now - t.Born).TotalSeconds > t.Lifetime || !TryGetState(t, now, out _, out _));
    }

    /// <summary>Where the round is now; false once it hit the ground.</summary>
    public static bool TryGetState(Tracer tracer, TimeSpan now, out Vector2 position, out float altitude)
    {
        var t = (float) (now - tracer.Born).TotalSeconds;
        position = tracer.Start + tracer.Velocity * t;
        altitude = tracer.Altitude + tracer.VerticalSpeed * t - tracer.Gravity * t * t / 2f;
        return altitude > 0f;
    }
}