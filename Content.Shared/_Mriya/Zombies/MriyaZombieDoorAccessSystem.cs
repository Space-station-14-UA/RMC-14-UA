using Content.Shared.Access;
using Content.Shared.Access.Components;
using Robust.Shared.Prototypes;

namespace Content.Shared._Mriya.Zombies;

public sealed class MriyaZombieDoorAccessSystem : EntitySystem
{
    [Dependency] private readonly IPrototypeManager _protos = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<MriyaZombieDoorAccessComponent, GetAccessTagsEvent>(OnGetAccess);
    }

    private void OnGetAccess(Entity<MriyaZombieDoorAccessComponent> ent, ref GetAccessTagsEvent args)
    {
        foreach (var proto in _protos.EnumeratePrototypes<AccessLevelPrototype>())
        {
            args.Tags.Add(proto.ID);
        }
    }
}
