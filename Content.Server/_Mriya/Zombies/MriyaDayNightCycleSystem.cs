using Content.Shared._RMC14.Light;
using Robust.Shared.Map.Components;
using Robust.Shared.Timing;

namespace Content.Server._Mriya.Zombies;

public sealed class MriyaDayNightCycleSystem : EntitySystem
{
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly RMCAmbientLightSystem _ambient = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<MriyaDayNightCycleComponent, MapInitEvent>(OnMapInit);
    }

    private void OnMapInit(Entity<MriyaDayNightCycleComponent> ent, ref MapInitEvent args)
    {
        ent.Comp.NextFlip = _timing.CurTime + ent.Comp.Period / 2;
        ent.Comp.Nightward = true;
    }

    public void StartWithDay(EntityUid marker)
    {
        if (!TryComp<MriyaDayNightCycleComponent>(marker, out var cycle)
            || !TryComp<TransformComponent>(marker, out var xform))
        {
            return;
        }

        var gridUid = xform.GridUid ?? _transform.GetGrid(marker);
        if (gridUid == null || !TryComp<MapGridComponent>(gridUid, out _))
            return;

        var light = EnsureComp<RMCAmbientLightComponent>(gridUid.Value);
        _ambient.SetColor((gridUid.Value, light), cycle.DayColor, TimeSpan.Zero);

        cycle.Nightward = true;
        cycle.NextFlip = _timing.CurTime + cycle.Period / 2;
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var now = _timing.CurTime;
        var query = EntityQueryEnumerator<MriyaDayNightCycleComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var cycle, out var xform))
        {
            if (now < cycle.NextFlip)
                continue;

            var gridUid = xform.GridUid ?? _transform.GetGrid(uid);
            if (gridUid == null || !TryComp<MapGridComponent>(gridUid, out _))
                continue;

            var light = EnsureComp<RMCAmbientLightComponent>(gridUid.Value);
            if (cycle.Nightward)
                _ambient.SetColor((gridUid.Value, light), cycle.NightColor, cycle.Period / 2);
            else
                _ambient.SetColor((gridUid.Value, light), cycle.DayColor, cycle.Period / 2);

            cycle.Nightward = !cycle.Nightward;
            cycle.NextFlip = now + cycle.Period / 2;
        }
    }
}
