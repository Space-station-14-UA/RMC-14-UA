using System.Numerics;
using Content.Shared._Mriya.Aircraft;
using Robust.Client.Graphics;
using Robust.Shared.Prototypes;

namespace Content.Client._Mriya.Aircraft;

/// <summary>Selected weapon, launch cue and countermeasure counts, under the altitude tape.</summary>
public sealed partial class MRJetOverlay
{
    [Dependency] private readonly IPrototypeManager _prototype = default!;
    [Dependency] private readonly IComponentFactory _compFactory = default!;

    private void DrawWeapons(DrawingHandleScreen handle, EntityUid uid, Vector2 at)
    {
        if (!_entities.TryGetComponent(uid, out MRJetWeaponsComponent? weapons))
            return;

        var line = _font.GetLineHeight(1f) + 2f;
        var seeker = SelectedSeeker(weapons, out var name);

        if (seeker == null)
        {
            Text(handle, _font, Loc.GetString("mriya-jet-weapon-none"), at, CautionColor, 0f, 0f);
        }
        else
        {
            Text(handle, _font, Loc.GetString("mriya-jet-weapon-selected", ("name", name), ("count", weapons.SelectedCount)),
                at, HudColor, 0f, 0f);
            at.Y += line;

            string cue;
            Color color;
            if (weapons.Ready)
            {
                cue = seeker == MRMissileSeeker.Infrared ? "mriya-jet-weapon-tone" : "mriya-jet-weapon-shoot";
                color = HudColor;
            }
            else
            {
                cue = seeker switch
                {
                    MRMissileSeeker.Infrared => "mriya-jet-weapon-no-tone",
                    MRMissileSeeker.SemiActive => "mriya-jet-weapon-no-lock",
                    _ => "mriya-jet-weapon-maddog",
                };
                color = CautionColor;
            }

            var blink = weapons.Ready && (int) (_timing.RealTime.TotalSeconds * 3) % 2 == 0;
            if (!weapons.Ready || blink)
                Text(handle, _font, Loc.GetString(cue), at, color, 0f, 0f);
        }

        at.Y += line;
        var cmColor = weapons.Flares == 0 || weapons.Chaff == 0 ? CautionColor : HudColor;
        Text(handle, _fontSmall, Loc.GetString("mriya-jet-weapon-countermeasures",
            ("flares", weapons.Flares), ("chaff", weapons.Chaff)), at, cmColor, 0f, 0f);
    }

    private MRMissileSeeker? SelectedSeeker(MRJetWeaponsComponent weapons, out string name)
    {
        name = string.Empty;
        if (weapons.Selected is not { } selected ||
            weapons.SelectedCount == 0 ||
            !_prototype.TryIndex(selected, out var itemProto) ||
            !itemProto.TryGetComponent(out MRMissileItemComponent? item, _compFactory) ||
            !_prototype.TryIndex(item.Missile, out var missileProto) ||
            !missileProto.TryGetComponent(out MRMissileComponent? missile, _compFactory))
        {
            return null;
        }

        name = Loc.GetString(item.HudName);
        return missile.Seeker;
    }
}