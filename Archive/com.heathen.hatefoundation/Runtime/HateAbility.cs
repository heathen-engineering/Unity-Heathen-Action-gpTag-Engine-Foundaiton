using System;
using System.Collections.Generic;
using Heathen.GameplayTags;

namespace Heathen.HATE
{
    /// <summary>
    /// An ability's static definition (A) (HATE-Spec §8): the effects it applies on activation, its cooldown,
    /// charges, and an optional resource cost. Cost and cooldown are not special primitives in the full model
    /// (Cost = an Effect, Cooldown = a Condition); this slice models a simple resource cost + timer.
    /// <para>
    /// <b>Charges (GAS parity):</b> an ability holds up to <see cref="MaxCharges"/> charges (default 1).
    /// Activation consumes one charge and, if the recharge timer is idle, starts it; a charge is restored each
    /// time <see cref="WithCooldown"/> elapses, up to the maximum. So <see cref="Cooldown"/> is the
    /// <em>per-charge recharge time</em>, and an ability with multiple charges can fire again while others
    /// recharge. With the default single charge this is exactly the classic cooldown-gated ability.
    /// </para>
    /// Targeting input schema and Condition-composed gating come later.
    /// </summary>
    public sealed class HateAbilityDef
    {
        internal double Cooldown;
        internal int MaxCharges = 1;
        internal HateTargetMode TargetMode = HateTargetMode.Supplied;
        internal HateSourceMode SourceMode = HateSourceMode.Caster;   // who pays the cost (§8.1); default = the caster
        internal GameplayTag[] Effects = Array.Empty<GameplayTag>();
        internal GameplayTag CostResource;   // default (invalid) = free
        internal double CostAmount;
        internal HateCondition[] Requirements = Array.Empty<HateCondition>();
        internal GameplayTag[] SourceEffects = Array.Empty<GameplayTag>(); // cost effects applied to each resolved source
        internal IHatePredicate Predicate;   // the redesign's eligibility predicate (a tree), evaluated over OnEntity
        internal HateAction Action;          // the redesign's Action (guarded steps + fork): what the ability does

        // Charge meter (the redesign's "Ability Charge" / heat mechanic): a per-ability-row float resource, changed
        // by ChargeChange on each activation and refilled by ChargeRegen per second (charge-time), gated so the
        // change may only apply while the result stays within [ChargeMin, ChargeMax]. Distinct from the discrete
        // MaxCharges stack above: this is a continuous meter (heat/focus), not a count of stored uses.
        internal bool HasChargeMeter;
        internal double ChargeStart;   // the meter's value at grant
        internal double ChargeMin;     // lower bound (0 for an unsigned meter)
        internal double ChargeMax;     // upper bound (e.g. 100 heat)
        internal double ChargeChange;  // applied to the meter on each activation (e.g. +5 heat per use)
        internal double ChargeRegen;   // meter change per second from TickAbilityMeters (charge-time; e.g. -10/s cooldown)

        // Attribute changes (the redesign's "Ability Attribute Change"): instant deltas to the activator's Trait
        // attributes on activation. A negative delta is a cost (gates: activation fails without enough); a positive
        // delta is a gain. The trait's own shape (clamp/range) keeps the result in bounds. Stackable, so a list.
        internal List<(GameplayTag attr, double delta)> AttributeChanges;

        // Category cooldown/charge (the redesign's "Ability Category Cooldown/Charge"): a cooldown or charge pool
        // SHARED across every ability that names the same Trait-attribute counter (e.g. all fire spells share
        // FireCooldown). Category cooldown gates while the counter > 0 and stamps it to the duration on use (the
        // counter ticks down in the owning trait's pipeline). Category charge gates while the counter < the amount
        // and spends it on use (the game refills the pool). Both read/write the activator's Trait attribute.
        internal GameplayTag CategoryCooldownCounter; internal double CategoryCooldownDuration;
        internal GameplayTag CategoryChargeCounter;   internal double CategoryChargeAmount;

        public HateAbilityDef WithCooldown(double cooldown) { Cooldown = cooldown; return this; }
        /// <summary>Sets how the ability selects targets (default <see cref="HateTargetMode.Supplied"/>).</summary>
        public HateAbilityDef WithTargeting(HateTargetMode mode) { TargetMode = mode; return this; }
        /// <summary>Shorthand for a self-targeted ability (<see cref="HateTargetMode.Caster"/>).</summary>
        public HateAbilityDef SelfTargeted() { TargetMode = HateTargetMode.Caster; return this; }
        /// <summary>Sets who pays the cost — the source selector (§8.1; default <see cref="HateSourceMode.Caster"/>).
        /// <see cref="HateSourceMode.Supplied"/> pays from the invocation's source set (sacrifice / drain).</summary>
        public HateAbilityDef WithSource(HateSourceMode mode) { SourceMode = mode; return this; }
        /// <summary>Sets the maximum charges (clamped to at least 1). The cooldown becomes the per-charge recharge time.</summary>
        public HateAbilityDef WithCharges(int maxCharges) { MaxCharges = maxCharges < 1 ? 1 : maxCharges; return this; }
        public HateAbilityDef Applies(params GameplayTag[] effects) { Effects = effects ?? Array.Empty<GameplayTag>(); return this; }
        public HateAbilityDef Costs(GameplayTag resource, double amount) { CostResource = resource; CostAmount = amount; return this; }
        /// <summary>Eligibility conditions (all must hold against the caster) — the Condition half of §8's cost/cooldown model.</summary>
        public HateAbilityDef Requires(params HateCondition[] conditions) { Requirements = conditions ?? Array.Empty<HateCondition>(); return this; }
        /// <summary>Cost effects applied to each resolved <em>source</em> on activation (§8.1) — the Effect half:
        /// consume ammo/resource, stamp a cooldown timer, self-debuff, or drain a sacrificed source. With the
        /// default <see cref="HateSourceMode.Caster"/> the source is the caster.</summary>
        public HateAbilityDef AppliesToSource(params GameplayTag[] effects) { SourceEffects = effects ?? Array.Empty<GameplayTag>(); return this; }
        /// <summary>Alias of <see cref="AppliesToSource"/> kept for the common caster-pays case (default source mode).</summary>
        public HateAbilityDef AppliesToCaster(params GameplayTag[] effects) => AppliesToSource(effects);

        /// <summary>Set the redesign eligibility <b>predicate</b> (an <see cref="IHatePredicate"/> tree), evaluated
        /// over the activator (OnEntity) by <c>Activate(ability, onEntity, sources, targets)</c>.</summary>
        public HateAbilityDef WithPredicate(IHatePredicate predicate) { Predicate = predicate; return this; }

        /// <summary>Set the redesign <b>Action</b> (guarded steps + fork) — what the ability does on activation.</summary>
        public HateAbilityDef WithAction(HateAction action) { Action = action; return this; }

        /// <summary>Add a <b>charge meter</b> (the "Ability Charge" / heat mechanic): a per-row float that starts at
        /// <paramref name="start"/>, is moved by <paramref name="changePerUse"/> on each activation, and is gated so
        /// the ability can only fire while the result stays within [<paramref name="min"/>, <paramref name="max"/>].
        /// E.g. <c>WithChargeMeter(0, 0, 100, 5)</c> = +5 heat per use, blocked at 100.</summary>
        public HateAbilityDef WithChargeMeter(double start, double min, double max, double changePerUse)
        { HasChargeMeter = true; ChargeStart = start; ChargeMin = min; ChargeMax = max; ChargeChange = changePerUse; return this; }

        /// <summary>Set the charge meter's <b>charge-time</b>: a per-second change applied by <see cref="M:Heathen.HATE.HateWorld.TickAbilityMeters(System.Double)"/>,
        /// clamped to [min, max]. E.g. <c>-10</c> bleeds 10 heat per second back toward 0.</summary>
        public HateAbilityDef WithChargeTime(double regenPerSecond) { ChargeRegen = regenPerSecond; return this; }

        /// <summary>Add an <b>attribute change</b> (the "Ability Attribute Change"): an instant delta applied to the
        /// activator's Trait attribute <paramref name="attr"/> on activation. A negative <paramref name="delta"/>
        /// costs (activation fails without enough); a positive one is a gain. Stackable. The trait's shape keeps the
        /// result in bounds. E.g. <c>WithAttributeChange(Stamina, -20)</c>.</summary>
        public HateAbilityDef WithAttributeChange(GameplayTag attr, double delta)
        {
            (AttributeChanges ??= new List<(GameplayTag, double)>()).Add((attr, delta));
            return this;
        }

        /// <summary>Add a <b>category cooldown</b> shared through the Trait-attribute <paramref name="counter"/>:
        /// activation is blocked while the counter is above 0, and stamps it to <paramref name="seconds"/> on use.
        /// The counter ticks down in its owning trait's pipeline (auto-wired by codegen). Every ability naming the
        /// same counter shares the cooldown (e.g. all fire spells).</summary>
        public HateAbilityDef WithCategoryCooldown(GameplayTag counter, double seconds)
        { CategoryCooldownCounter = counter; CategoryCooldownDuration = seconds; return this; }

        /// <summary>Add a <b>category charge</b> pool shared through the Trait-attribute <paramref name="counter"/>:
        /// activation is blocked while the counter is below <paramref name="amountPerUse"/>, and spends that much on
        /// use. The game refills the pool. Every ability naming the same counter draws from the one pool.</summary>
        public HateAbilityDef WithCategoryCharge(GameplayTag counter, double amountPerUse)
        { CategoryChargeCounter = counter; CategoryChargeAmount = amountPerUse; return this; }
    }

    /// <summary>
    /// A polled despawn event (HATE-Spec §14): carries the EntityId plus the engine handle (<see cref="ExternalRef"/>)
    /// captured before the row was freed, so an engine bridge can still destroy the right visual.
    /// </summary>
    public readonly struct HateDespawn
    {
        public readonly EntityId Entity;
        public readonly ulong ExternalRef;
        public HateDespawn(EntityId entity, ulong externalRef) { Entity = entity; ExternalRef = externalRef; }
    }
}
