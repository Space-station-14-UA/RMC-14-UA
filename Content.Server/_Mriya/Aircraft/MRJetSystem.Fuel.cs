using Content.Shared._Mriya.Aircraft;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.FixedPoint;

namespace Content.Server._Mriya.Aircraft;

/// <summary>
/// Fuel lives in a normal solution (default: welding fuel in "tank"), so jerry cans and fuel tanks refill it.
/// Burn is lowest at cruise throttle, grows the further you are from it, and multiplies on afterburner.
/// A damaged fuel tank leaks.
/// </summary>
public sealed partial class MRJetSystem
{
    [Dependency] private readonly SharedSolutionContainerSystem _solution = default!;

    private void UpdateFuel(Entity<MRJetComponent> jet, float dt)
    {
        var c = jet.Comp;
        if (!_solution.ResolveSolution(jet.Owner, c.FuelSolution, ref c.FuelSolutionEnt, out var solution))
            return;

        var burn = c.EngineState switch
        {
            MRJetEngineState.Running => FuelBurn(c),
            MRJetEngineState.Starting => c.FuelBurnIdle,
            _ => 0f,
        };

        var tank = MRJetHelpers.PartRatio(c, MRJetPart.FuelTank);
        if (tank < 1f)
            burn += (1f - tank) * c.FuelLeakRate;

        var fuel = solution.GetTotalPrototypeQuantity(c.FuelReagent);
        c.FuelBurnAccumulator += burn * dt;

        // FixedPoint2 only has 0.01 precision: burn in chunks
        if (c.FuelBurnAccumulator >= 0.1f && fuel > FixedPoint2.Zero)
        {
            var amount = FixedPoint2.Min(FixedPoint2.New(c.FuelBurnAccumulator), fuel);
            _solution.RemoveReagent(c.FuelSolutionEnt!.Value, c.FuelReagent, amount);
            c.FuelBurnAccumulator = MathF.Max(0f, c.FuelBurnAccumulator - (float) amount);
            fuel = solution.GetTotalPrototypeQuantity(c.FuelReagent);
        }

        var fraction = solution.MaxVolume > FixedPoint2.Zero ? (float) (fuel / solution.MaxVolume) : 0f;
        if (MathF.Abs(fraction - c.FuelFraction) > 0.001f)
        {
            c.FuelFraction = fraction;
            Dirty(jet);
        }

        if (fuel <= FixedPoint2.Zero && c.EngineState != MRJetEngineState.Off)
        {
            StopEngine(jet);
            PilotPopup(jet, "mriya-jet-out-of-fuel");
        }
    }

    /// <summary>Units per second with the engine running.</summary>
    private static float FuelBurn(MRJetComponent c)
    {
        // 0 at cruise, 1 at idle or full throttle
        var off = (c.Throttle - c.CruiseThrottle) / MathF.Max(c.CruiseThrottle, 1f - c.CruiseThrottle);
        var burn = c.FuelBurnIdle + c.FuelBurnRate * c.Throttle * (1f + c.OffCruisePenalty * off * off);

        if (c.Throttle >= c.AfterburnerThreshold)
            burn *= c.AfterburnerFuelMultiplier;

        return burn;
    }
}