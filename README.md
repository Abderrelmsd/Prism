# Prism

Feature flags and gates. **Flags** hide unfinished work or roll a feature out; **gates** keep a feature off unless the context qualifies,
for example a fiscal or e-invoicing feature that is certified only in some countries. Tenants can be switched individually, and a
flag can reach a stable percentage of tenants.

## Install

```bash
dotnet add package Abderrelmsd.Prism
```

## Quick start

```csharp
services.AddPrism(o => configuration.GetSection(PrismOptions.SectionName).Bind(o));
services.AddFeature(new FeatureDefinition("einvoicing.clearance", "Clearing invoices with the tax authority", FeatureKind.Gate));
services.AddFeature(new FeatureDefinition("planning.board", "The new planning board"));

var context = new FeatureContext(tenantId, new Dictionary<string, string> { ["country"] = "PL" });
if (await features.IsEnabledAsync("einvoicing.clearance", context)) { /* ... */ }
var decision = await features.DecideAsync("planning.board", context);   // Enabled + Reason, for support screens
```

```json
{ "Prism": {
    "Gates":    { "einvoicing.clearance": { "country": [ "PL", "IT" ] } },
    "Flags":    { "search.semantic": false },
    "Rollouts": { "planning.board": 25 } } }
```

## How a decision is made

1. **A gate must be open**: every attribute it lists must match the context (a missing attribute means closed). Nothing passes a closed
   gate, not even a tenant override.
2. **The tenant's override** (`IFeatureOverrideStore`), when there is one.
3. **Configuration**: a flag set in `Flags`, else a `Rollouts` percentage (the same tenants every time; each feature picks its own first
   tenants).
4. **The default**: a gate is on once open; a flag is off unless `DefaultEnabled`.

`DecideAsync` tells the reason (`GateClosed`, `TenantOverride`, `Configured`, `Rollout`, `Default`, `Unknown`). An unknown feature is off.

## Overrides

`IFeatureOverrideStore` keeps tenants' switches; the default keeps them in memory. Register your own (backed by your database) before
`AddPrism`. `SetAsync(tenant, feature, null)` clears a switch.

## Configuration

Section `Prism`: `Flags`, `Gates` and `Rollouts` as above. Options are read through `IOptionsMonitor`, so a configuration reload takes
effect at once.

## Depends on

Nothing else from this set of packages.
