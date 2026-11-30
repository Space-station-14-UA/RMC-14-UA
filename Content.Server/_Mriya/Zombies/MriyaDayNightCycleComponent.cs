using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Server._Mriya.Zombies;

[RegisterComponent]
public sealed partial class MriyaDayNightCycleComponent : Component
{

    [DataField]
    public TimeSpan Period = TimeSpan.FromMinutes(20);

    [DataField]
    public Color DayColor = Color.FromHex("#FFE3B3");

    [DataField]
    public Color NightColor = Color.FromHex("#101736");

    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer))]
    public TimeSpan NextFlip = TimeSpan.Zero;

    [DataField]
    public bool Nightward = true;
}
