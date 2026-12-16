namespace Content.Shared._Mriya.RoundEnd;

public readonly record struct PlayerPlantedWeedsEvent(EntityUid User, int Amount = 1);

public readonly record struct PlayerBuiltBarricadeEvent(EntityUid User, int Amount = 1);

public readonly record struct PlayerHealedOtherEvent(EntityUid Healer, EntityUid Target, float Amount);

public readonly record struct PlayerRepairedGeneratorEvent(EntityUid User, EntityUid Generator);

public readonly record struct PlayerRepairedBarricadeEvent(EntityUid User, int Amount = 1);

public readonly record struct PlayerPerformedCprEvent(EntityUid Healer, EntityUid Target);
