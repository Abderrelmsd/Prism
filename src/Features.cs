using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace Prism;

/// <summary>How a feature is switched.</summary>
public enum FeatureKind
{
    /// <summary>A flag for unfinished work or a rollout: off until switched on (or on, with <see cref="FeatureDefinition.DefaultEnabled"/>).</summary>
    Flag,

    /// <summary>
    /// A gate: off unless the context qualifies (<see cref="PrismOptions.Gates"/>: a certified country, say). Nothing can switch it on for a
    /// context that does not qualify; within one that does it is on unless switched off.
    /// </summary>
    Gate,
}

/// <summary>A switchable feature the product registers in code.</summary>
public sealed record FeatureDefinition(string Id, string Description, FeatureKind Kind = FeatureKind.Flag, bool DefaultEnabled = false);

/// <summary>What a decision is made for: the tenant (overrides, rollouts) and attributes the gates check (<c>country</c> → <c>EE</c>).</summary>
public sealed record FeatureContext(string? TenantId = null, IReadOnlyDictionary<string, string>? Attributes = null)
{
    public string? Attribute(string name) => Attributes is not null && Attributes.TryGetValue(name, out var value) ? value : null;
}

/// <summary>Why a feature is on or off, for support screens and logs.</summary>
public enum FeatureReason { Unknown, GateClosed, TenantOverride, Configured, Rollout, Default }

public sealed record FeatureDecision(string Feature, bool Enabled, FeatureReason Reason);

/// <summary>Decides features for a context.</summary>
public interface IFeatureFlags
{
    IReadOnlyCollection<FeatureDefinition> Definitions { get; }

    Task<bool> IsEnabledAsync(string feature, FeatureContext context, CancellationToken cancellationToken = default);

    Task<FeatureDecision> DecideAsync(string feature, FeatureContext context, CancellationToken cancellationToken = default);

    /// <summary>Every feature that is on for the context, by id.</summary>
    Task<IReadOnlyList<string>> EnabledAsync(FeatureContext context, CancellationToken cancellationToken = default);
}

/// <summary>Per-tenant switches (early access, a pilot). In memory by default; a product stores them in its own database.</summary>
public interface IFeatureOverrideStore
{
    Task<IReadOnlyDictionary<string, bool>> GetAsync(string tenantId, CancellationToken cancellationToken = default);

    /// <summary>Sets (true/false) or clears (null) a tenant's switch.</summary>
    Task SetAsync(string tenantId, string feature, bool? enabled, CancellationToken cancellationToken = default);
}

/// <summary>Configuration section <c>Prism</c>.</summary>
public sealed class PrismOptions
{
    public const string SectionName = "Prism";

    /// <summary>Feature → on/off everywhere (a gate still needs a qualifying context).</summary>
    public Dictionary<string, bool> Flags { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Gate → attribute → the values that qualify, e.g. <c>einvoicing.clearance</c> → <c>country</c> → <c>[EE, PL]</c>. Every attribute listed must match.</summary>
    public Dictionary<string, Dictionary<string, string[]>> Gates { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Flag → percentage of tenants it is on for (0–100), the same tenants every time.</summary>
    public Dictionary<string, int> Rollouts { get; set; } = new(StringComparer.Ordinal);
}

internal sealed class FeatureFlags(IEnumerable<FeatureDefinition> definitions, IFeatureOverrideStore overrides, IOptionsMonitor<PrismOptions> options) : IFeatureFlags
{
    private readonly Dictionary<string, FeatureDefinition> _features = definitions.GroupBy(d => d.Id, StringComparer.Ordinal)
        .ToDictionary(g => g.Key, g => g.Count() == 1 ? g.Single() : throw new InvalidOperationException($"Feature '{g.Key}' is registered twice."), StringComparer.Ordinal);

    public IReadOnlyCollection<FeatureDefinition> Definitions => _features.Values;

    public async Task<bool> IsEnabledAsync(string feature, FeatureContext context, CancellationToken ct = default) => (await DecideAsync(feature, context, ct)).Enabled;

    public async Task<FeatureDecision> DecideAsync(string feature, FeatureContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!_features.TryGetValue(feature, out var definition)) return new FeatureDecision(feature, false, FeatureReason.Unknown);
        var tenantOverrides = context.TenantId is { } tenant ? await overrides.GetAsync(tenant, ct) : null;
        return Decide(definition, context, options.CurrentValue, tenantOverrides?.TryGetValue(feature, out var o) == true ? o : null);
    }

    public async Task<IReadOnlyList<string>> EnabledAsync(FeatureContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var tenantOverrides = context.TenantId is { } tenant ? await overrides.GetAsync(tenant, ct) : null;
        var o = options.CurrentValue;
        return [.. _features.Values.Where(f => Decide(f, context, o, tenantOverrides?.TryGetValue(f.Id, out var v) == true ? v : null).Enabled).Select(f => f.Id).Order(StringComparer.Ordinal)];
    }

    /// <summary>The gate first (nothing passes a closed one), then the tenant's override, then configuration (flag, rollout), then the default.</summary>
    internal static FeatureDecision Decide(FeatureDefinition feature, FeatureContext context, PrismOptions options, bool? tenantOverride)
    {
        if (feature.Kind == FeatureKind.Gate && !GateOpen(feature.Id, context, options)) return new(feature.Id, false, FeatureReason.GateClosed);
        if (tenantOverride is { } overridden) return new(feature.Id, overridden, FeatureReason.TenantOverride);
        if (options.Flags.TryGetValue(feature.Id, out var flag)) return new(feature.Id, flag, FeatureReason.Configured);
        if (options.Rollouts.TryGetValue(feature.Id, out var percent) && context.TenantId is { } tenant)
            return new(feature.Id, Bucket(feature.Id, tenant) < Math.Clamp(percent, 0, 100), FeatureReason.Rollout);
        return new(feature.Id, feature.Kind == FeatureKind.Gate || feature.DefaultEnabled, FeatureReason.Default);
    }

    private static bool GateOpen(string feature, FeatureContext context, PrismOptions options) =>
        options.Gates.TryGetValue(feature, out var rules) && rules.Count > 0 &&
        rules.All(r => context.Attribute(r.Key) is { } value && r.Value.Contains(value, StringComparer.OrdinalIgnoreCase));

    /// <summary>0–99 from the feature and tenant: stable, and different features roll out to different tenants first.</summary>
    internal static int Bucket(string feature, string tenant) =>
        (int)(BitConverter.ToUInt32(SHA256.HashData(Encoding.UTF8.GetBytes($"{feature}|{tenant}")), 0) % 100);
}

internal sealed class InMemoryFeatureOverrideStore : IFeatureOverrideStore
{
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, bool>> _tenants = new(StringComparer.Ordinal);

    public Task<IReadOnlyDictionary<string, bool>> GetAsync(string tenantId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyDictionary<string, bool>>(_tenants.TryGetValue(tenantId, out var map) ? new Dictionary<string, bool>(map) : new Dictionary<string, bool>());

    public Task SetAsync(string tenantId, string feature, bool? enabled, CancellationToken cancellationToken = default)
    {
        var map = _tenants.GetOrAdd(tenantId, _ => new ConcurrentDictionary<string, bool>(StringComparer.Ordinal));
        if (enabled is { } on) map[feature] = on; else map.TryRemove(feature, out _);
        return Task.CompletedTask;
    }
}
