using Content.Shared._Mriya.CCVar;
using Content.Client._RMC14.Xenonids.Construction;
using Content.Shared._RMC14.Sprite;
using Robust.Client.GameObjects;
using Robust.Client.ResourceManagement;
using Robust.Shared.Configuration;
using Robust.Shared.Serialization.TypeSerializers.Implementations;
using System.Linq;

namespace Content.Client._RMC14.Sprite;

public sealed class MriyaOldSpriteVisualizerSystem : VisualizerSystem<MriyaOldSpriteComponent>
{

    [Dependency] private IConfigurationManager _configuration = default!;
    [Dependency] private IResourceCache _resourceCache = default!;
    [Dependency] private SpriteSystem _sprite = default!;

    private UsedSpriteMode _spriteMode;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<MriyaOldSpriteComponent, ComponentStartup>(OnInit);

        Subs.CVar(_configuration, MriyaCVars.MRUseOldSprites, OnAlternateSpriteChange, true);
    }

    private void OnAlternateSpriteChange(int value, in CVarChangeInfo info)
    {
        _spriteMode = (UsedSpriteMode) value;

        var query = EntityQueryEnumerator<MriyaOldSpriteComponent>();

        while (query.MoveNext(out var uid, out var comp))
        {
            ChangeSprite((uid, comp));
        }
    }

    private void OnInit(Entity<MriyaOldSpriteComponent> ent, ref ComponentStartup args)
    {
        ChangeSprite((ent, ent.Comp));
    }

    protected override void OnAppearanceChange(EntityUid uid, MriyaOldSpriteComponent component, ref AppearanceChangeEvent args)
    {
        base.OnAppearanceChange(uid, component, ref args);

        ChangeSprite((uid, component));
    }

    private void ChangeSprite(Entity<MriyaOldSpriteComponent> ent)
    {
        if (!TryComp<SpriteComponent>(ent, out var sprite))
            return;

        var newSprite = _spriteMode switch
        {
            UsedSpriteMode.Old => ent.Comp.OldSprite,
            UsedSpriteMode.Classic => ent.Comp.ClassicSprite,
            _ => ent.Comp.NormalSprite,
        };

        if (string.IsNullOrWhiteSpace(newSprite))
            newSprite = ent.Comp.NormalSprite;

        if (string.IsNullOrWhiteSpace(newSprite))
            return;

        if (!_resourceCache.TryGetResource<RSIResource>(SpriteSpecifierSerializer.TextureRoot / newSprite, out var res))
        {
            Log.Error("Unable to load RSI '{0}'. Trace:\n{1}", newSprite, Environment.StackTrace);
            return;
        }

        if (sprite.BaseRSI != res.RSI)
        {
            sprite.BaseRSI = res.RSI;

        for (var i = 0; i < sprite.AllLayers.Count(); i++)
        {
            var layer = sprite[i];

            // rsi size could've changed, so we update the bounds
            if (layer.Rsi == null &&
                layer.RsiState.IsValid &&
                _sprite.TryGetLayer((ent.Owner, sprite), i, out var spriteLayer, false))
            {
                _sprite.LayerSetRsiState(spriteLayer, layer.RsiState, refresh: true);
            }

            //Reset frames
            sprite.LayerSetAnimationTime(i, 0);
        }
        }
    }
}
