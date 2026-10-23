using Microsoft.Extensions.DependencyInjection;

namespace Prism.Tests;

public class PrismTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly FeatureDefinition Clearance = new("einvoicing.clearance", "Clearing invoices with the tax authority", FeatureKind.Gate);
    private static readonly FeatureDefinition Board = new("planning.board", "The new planning board");
    private static readonly FeatureDefinition Search = new("search.semantic", "Semantic search", DefaultEnabled: true);

    private static ServiceProvider Build(Action<PrismOptions>? configure = null)
    {
        var s = new ServiceCollection();
        s.AddPrism(configure);
        s.AddFeature(Clearance).AddFeature(Board).AddFeature(Search);
        return s.BuildServiceProvider();
    }

    private static FeatureContext In(string country, string tenant = "t1") => new(tenant, new Dictionary<string, string> { ["country"] = country });

    [Fact]
    public async Task A_gate_opens_only_where_the_context_qualifies_and_no_override_forces_it()
    {
        using var sp = Build(o => o.Gates["einvoicing.clearance"] = new() { ["country"] = ["PL", "IT"] });
        var flags = sp.GetRequiredService<IFeatureFlags>();
        await sp.GetRequiredService<IFeatureOverrideStore>().SetAsync("t1", "einvoicing.clearance", true, Ct);

        Assert.Equal(new FeatureDecision("einvoicing.clearance", false, FeatureReason.GateClosed), await flags.DecideAsync("einvoicing.clearance", In("EE"), Ct));
        Assert.True(await flags.IsEnabledAsync("einvoicing.clearance", In("pl"), Ct));
        Assert.False(await flags.IsEnabledAsync("einvoicing.clearance", new FeatureContext("t1"), Ct), "no country, no gate");

        // Within a qualifying country a tenant can still switch it off.
        await sp.GetRequiredService<IFeatureOverrideStore>().SetAsync("t2", "einvoicing.clearance", false, Ct);
        Assert.False(await flags.IsEnabledAsync("einvoicing.clearance", In("PL", "t2"), Ct));
    }

    [Fact]
    public async Task Flags_follow_the_tenant_then_configuration_then_the_default()
    {
        using var sp = Build(o => o.Flags["search.semantic"] = false);
        var flags = sp.GetRequiredService<IFeatureFlags>();
        Assert.Equal(FeatureReason.Default, (await flags.DecideAsync("planning.board", In("EE"), Ct)).Reason);
        Assert.False(await flags.IsEnabledAsync("planning.board", In("EE"), Ct));
        Assert.Equal(new FeatureDecision("search.semantic", false, FeatureReason.Configured), await flags.DecideAsync("search.semantic", In("EE"), Ct));

        await sp.GetRequiredService<IFeatureOverrideStore>().SetAsync("t1", "planning.board", true, Ct);
        Assert.Equal(["planning.board"], await flags.EnabledAsync(In("EE"), Ct));
        await sp.GetRequiredService<IFeatureOverrideStore>().SetAsync("t1", "planning.board", null, Ct);
        Assert.Empty(await flags.EnabledAsync(In("EE"), Ct));

        Assert.Equal(FeatureReason.Unknown, (await flags.DecideAsync("no.such.feature", In("EE"), Ct)).Reason);
    }

    [Fact]
    public async Task A_rollout_reaches_the_same_share_of_tenants_every_time()
    {
        using var sp = Build(o => o.Rollouts["planning.board"] = 30);
        var flags = sp.GetRequiredService<IFeatureFlags>();
        var tenants = Enumerable.Range(0, 2000).Select(i => "tenant-" + i).ToList();
        var on = new List<string>();
        foreach (var t in tenants) if (await flags.IsEnabledAsync("planning.board", In("EE", t), Ct)) on.Add(t);

        Assert.InRange(on.Count, 500, 700);   // about 30 %
        foreach (var t in on.Take(50)) Assert.True(await flags.IsEnabledAsync("planning.board", In("EE", t), Ct), "stable");
    }

    [Fact]
    public void A_feature_is_registered_once()
    {
        var s = new ServiceCollection();
        s.AddPrism();
        s.AddFeature(Board).AddFeature(Board with { Description = "again" });
        Assert.Throws<InvalidOperationException>(() => s.BuildServiceProvider().GetRequiredService<IFeatureFlags>());
    }
}
