using Content.Shared._Mriya.Aircraft;
using Robust.Client.GameObjects;

namespace Content.Client._Mriya.Aircraft;

/// <summary>
/// Missiles, bombs, rockets and decoys: from the ground only the ones in the low band are visible, from the air all of them.
/// </summary>
public sealed class MRMissileVisualsSystem : EntitySystem
{
    [Dependency] private readonly SpriteSystem _sprite = default!;
    [Dependency] private readonly MRJetVisualsSystem _visuals = default!;

    public override void FrameUpdate(float frameTime)
    {
        var (_, viewerBand, _) = _visuals.GetViewer();
        var fromGround = viewerBand == MRAltitudeBand.Ground;

        var missiles = EntityQueryEnumerator<MRMissileComponent, SpriteComponent>();
        while (missiles.MoveNext(out var uid, out var missile, out var sprite))
        {
            _sprite.SetVisible((uid, sprite), !fromGround || missile.Altitude < missile.LowMax);
        }

        var bombs = EntityQueryEnumerator<MRBombComponent, SpriteComponent>();
        while (bombs.MoveNext(out var uid, out var bomb, out var sprite))
        {
            _sprite.SetVisible((uid, sprite), !fromGround || bomb.Altitude < bomb.LowMax);
        }

        var decoys = EntityQueryEnumerator<MRDecoyComponent, SpriteComponent>();
        while (decoys.MoveNext(out var uid, out var decoy, out var sprite))
        {
            _sprite.SetVisible((uid, sprite), !fromGround || decoy.Altitude < 200f);
        }
    }
}