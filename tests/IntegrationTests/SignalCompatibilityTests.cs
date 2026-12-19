using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Builder.Notifications;
using OoplesFinance.StockIndicators.Builder.Signals;
using OoplesFinance.StockIndicators.Indicators;

namespace OoplesFinance.StockIndicators.Tests.Unit.IntegrationTests;

/// <summary>
/// What v1.1.0 code meets now: every removed signal, backtest and handle member is still there, hidden and a compile
/// error naming its replacement; Build() refuses what it would drop; the boundaries keep their v1.1.0 meaning unless
/// another is asked for; and payloads keep the fields v1.1.0 sent.
/// </summary>
public sealed class SignalCompatibilityTests
{
    private static readonly Assembly Library = typeof(StockIndicatorBuilder).Assembly;

    private static Type Named(string fullName) =>
        Library.GetType(fullName) ?? throw new InvalidOperationException(fullName + " is missing");

    private const string Root = "OoplesFinance.StockIndicators.Builder.";

    // Every type v1.1.0 published that the run-based signals replaced.
    public static TheoryData<string> RemovedTypes() => new()
    {
        Root + "SignalOptions", Root + "SignalWindow", Root + "SignalHandle", Root + "SignalTrigger",
        Root + "SignalGroupMode", Root + "Catalogs.SignalCatalog", Root + "Backtest.BacktestEngine",
        Root + "Signals.SignalCondition", Root + "Signals.SignalRule", Root + "Signals.SignalGroupRule",
        Root + "Signals.SignalRuleBuilder", Root + "Signals.SignalEmissionBuilder",
        Root + "Signals.SignalRangeEmissionBuilder", Root + "Signals.SignalRangeRule",
        Root + "Signals.SignalGroupRuleBuilder", Root + "Signals.SignalGroupAggregationBuilder",
        Root + "Signals.SignalGroupState", Root + "Signals.CompoundSignalRule", Root + "Signals.SignalConditionSpec",
        Root + "Signals.CompoundOperator", Root + "Signals.CompoundSignalBuilder",
        Root + "Signals.CompoundConditionBuilder", Root + "Signals.ExtendedSignalRuleBuilder",
    };

    [Theory]
    [MemberData(nameof(RemovedTypes))]
    public void EachRemovedTypeIsStillThereHiddenAndACompileError(string fullName)
    {
        var type = Named(fullName);
        Assert.True(type.IsPublic);
        RequireHiddenError(type);
    }

    // Every v1.1.0 member signature, by declaring type, name and parameter types.
    public static TheoryData<string, string, string[]> RemovedMembers() => new()
    {
        { Root + "Backtest.BacktestEngine", ".ctor", new[] { Root + "IndicatorRuntime", "OoplesFinance.StockIndicators.Models.StockData", Root + "BacktestOptions", Root + "Backtest.PositionSizingOptions", Root + "Backtest.RiskManagementOptions" } },
        { Root + "Backtest.BacktestEngine", "Run", Array.Empty<string>() },
        { Root + "StockIndicatorBuilder", "Backtest", Array.Empty<string>() },
        { Root + "StockIndicatorBuilder", "Backtest", new[] { "System.Action`1[" + Root + "BacktestOptions]" } },
        { Root + "StockIndicatorBuilder", "ConfigureSignals", new[] { Root + "SignalOptions", "System.Action`1[" + Root + "Catalogs.SignalCatalog]" } },
        { Root + "StockIndicatorBuilder", "ConfigureSignals", new[] { "System.Action`1[" + Root + "Catalogs.SignalCatalog]" } },
        { Root + "Catalogs.SignalCatalog", "When", new[] { Root + "SeriesHandle" } },
        { Root + "Catalogs.SignalCatalog", "When", new[] { Root + "IndicatorKey" } },
        { Root + "Catalogs.SignalCatalog", "Signal", new[] { Root + "SeriesHandle" } },
        { Root + "Catalogs.SignalCatalog", "Group", new[] { Root + "Signals.SignalCondition[]" } },
        { Root + "SignalHandle", ".ctor", new[] { "System.Int32" } },
        { Root + "SignalHandle", "get_Id", Array.Empty<string>() },
        { Root + "SignalOptions", "get_DefaultWindow", Array.Empty<string>() },
        { Root + "SignalWindow", ".ctor", new[] { "System.Int32", "System.Nullable`1[System.TimeSpan]", "System.Nullable`1[System.Int32]", "System.Nullable`1[System.TimeSpan]" } },
        { Root + "SignalWindow", "FromBars", new[] { "System.Int32" } },
        { Root + "SignalWindow", "FromDuration", new[] { "System.TimeSpan" } },
        { Root + "SignalWindow", "Minutes", new[] { "System.Int32" } },
        { Root + "SignalWindow", "Hours", new[] { "System.Int32" } },
        { Root + "SignalWindow", "WithValidityBars", new[] { "System.Int32" } },
        { Root + "SignalWindow", "WithValidityDuration", new[] { "System.TimeSpan" } },
        { Root + "Catalogs.AutoTradingCatalog", "OnSignal", new[] { Root + "SignalHandle" } },
        { Root + "Catalogs.NotificationCatalog", "OnSignal", new[] { Root + "SignalHandle" } },
        { Root + "Trading.AutoTradeAdapterBuilder", "OnSignal", new[] { Root + "SignalHandle" } },
        { Root + "Notifications.NotificationEvent", ".ctor", new[] { Root + "SignalHandle", "System.String", "System.Double", "System.DateTime" } },
        { Root + "Trading.TradeRequest", ".ctor", new[] { Root + "SignalHandle", Root + "TradeAction", "System.DateTime" } },
        { Root + "Trading.AutoTradeRule", ".ctor", new[] { Root + "Trading.IAutoTradeAdapter", Root + "SignalHandle", Root + "TradeAction" } },
        { Root + "Trading.ExtendedAutoTradeRule", "get_SignalHandle", Array.Empty<string>() },
        { Root + "Notifications.NotificationRoute", "get_SignalHandles", Array.Empty<string>() },
    };

    [Theory]
    [MemberData(nameof(RemovedMembers))]
    public void EachRemovedSignatureIsStillThereHiddenAndACompileError(string typeName, string member, string[] parameters)
    {
        var type = Named(typeName);
        var parameterTypes = parameters.Select(Resolve).ToArray();
        MethodBase? found = member == ".ctor"
            ? type.GetConstructor(parameterTypes)
            : type.GetMethod(member, BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static, null, parameterTypes, null);
        Assert.True(found is not null, typeName + "." + member + "(" + string.Join(", ", parameters) + ") is missing");
        if (found is null) return;

        // A property's accessor carries no attribute of its own; the property does.
        MemberInfo marked = found;
        if (member.StartsWith("get_", StringComparison.Ordinal))
            marked = type.GetProperty(member.Substring(4)) ?? throw new InvalidOperationException(member);
        RequireHiddenError(marked);
    }

    private static Type Resolve(string name)
    {
        if (name.EndsWith("[]", StringComparison.Ordinal)) return Resolve(name.Substring(0, name.Length - 2)).MakeArrayType();
        var open = name.IndexOf('[');
        if (open > 0)
        {
            var generic = Type.GetType(name.Substring(0, open)) ?? throw new InvalidOperationException(name);
            return generic.MakeGenericType(Resolve(name.Substring(open + 1, name.Length - open - 2)));
        }

        return Type.GetType(name) ?? Library.GetType(name) ?? throw new InvalidOperationException(name);
    }

    private static void RequireHiddenError(MemberInfo member)
    {
        var obsolete = member.GetCustomAttribute<ObsoleteAttribute>();
        Assert.True(obsolete is not null, member.Name + " is not obsolete");
        Assert.True(obsolete?.IsError, member.Name + " is obsolete but not a compile error");
        Assert.Contains("MIGRATION.md", obsolete?.Message ?? string.Empty);
        Assert.Equal(EditorBrowsableState.Never, member.GetCustomAttribute<EditorBrowsableAttribute>()?.State);
    }

    public static TheoryData<string> OldCalls() => new()
    {
        "new StockIndicatorBuilder().ConfigureSignals(signals => { })",
        "new StockIndicatorBuilder().ConfigureSignals(new SignalOptions(), null)",
        "new StockIndicatorBuilder().Backtest()",
        "new StockIndicatorBuilder().Backtest(options => { })",
        "new SignalHandle(1)",
        "SignalWindow.FromBars(3)",
        "new OoplesFinance.StockIndicators.Builder.Backtest.BacktestEngine(null, null)",
    };

    [Theory]
    [MemberData(nameof(OldCalls))]
    public void AnOldCallIsACompileErrorThatNamesTheReplacement(string call)
    {
        var source = "using OoplesFinance.StockIndicators.Builder;\n"
            + "public static class Probe\n{\n    public static object Make() => " + call + ";\n}\n";
        var trusted = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        var references = trusted.Select(path => MetadataReference.CreateFromFile(path))
            .Append(MetadataReference.CreateFromFile(Library.Location));
        var compilation = CSharpCompilation.Create("Probe", [CSharpSyntaxTree.ParseText(source)], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();

        Assert.Contains(errors, error => error.Id == "CS0619" && error.GetMessage().Contains("MIGRATION.md"));
    }

    [Fact]
    public async Task BuildRefusesSignalsItWouldDropAndBuildAsyncRunsThem()
    {
        var bars = Enumerable.Range(0, 5).Select(i => new Bar(new DateTime(2024, 1, 1).AddDays(i), 1 + i, 1 + i, 1 + i, 1 + i, 1)).ToArray();
        var close = new Sma(1);
        var up = Condition.When(close).CrossesAbove(2);
        var builder = new StockIndicatorBuilder().ConfigureSource(Bars.From(bars)).ConfigureSignals(up);

        var refused = Assert.Throws<InvalidOperationException>(() => builder.Build());
        Assert.Contains("BuildAsync", refused.Message);

        using var run = await builder.BuildAsync();
        Assert.Single(run.Signals);
    }

    // Closes 1, 2, 3, 2, 1 against the level 2: v1.1.0 counted the level itself for Above and Below, left the
    // bounds out of Between, and reported a cross on the bar the series reached the level. A signal fires on the
    // first bar of each run of bars it holds on, so the bar it fires on shows which bars it held on.
    private static async Task<bool[]> Fired(ISignal signal)
    {
        var bars = new[] { 1d, 2, 3, 2, 1 }
            .Select((close, i) => new Bar(new DateTime(2024, 1, 1).AddDays(i), close, close, close, close, 1)).ToArray();
        using var run = await new StockIndicatorBuilder().ConfigureSource(Bars.From(bars)).ConfigureSignals(signal).BuildAsync();
        var fired = new bool[bars.Length];
        foreach (var e in run.Signals) fired[e.Index] = true;
        return fired;
    }

    [Fact]
    public async Task LevelsCountTheThresholdByDefaultAndNotWhenStrict()
    {
        var close = new Sma(1);
        // Held on bars 1-3, and only bar 2 when strict.
        Assert.Equal(new[] { false, true, false, false, false }, await Fired(Condition.When(close).IsAbove(2)));
        Assert.Equal(new[] { false, false, true, false, false }, await Fired(Condition.When(close).IsAbove(2, ThresholdMode.Strict)));
        // Held on bars 0-1 and 3-4, and only bars 0 and 4 when strict.
        Assert.Equal(new[] { true, false, false, true, false }, await Fired(Condition.When(close).IsBelow(2)));
        Assert.Equal(new[] { true, false, false, false, true }, await Fired(Condition.When(close).IsBelow(2, ThresholdMode.Strict)));
    }

    [Fact]
    public async Task BetweenLeavesTheBoundsOutByDefaultAndIncludesThemWhenAsked()
    {
        var close = new Sma(1);
        // Held on bars 1 and 3 alone, and on every bar with the bounds included.
        Assert.Equal(new[] { false, true, false, true, false }, await Fired(Condition.When(close).IsBetween(1, 3)));
        Assert.Equal(new[] { true, false, false, false, false }, await Fired(Condition.When(close).IsBetween(1, 3, ThresholdMode.Inclusive)));
    }

    [Fact]
    public async Task ACrossIsTheBarTheLevelIsReachedByDefaultAndLeftWhenAsked()
    {
        var close = new Sma(1);
        Assert.Equal(new[] { false, true, false, false, false }, await Fired(Condition.When(close).CrossesAbove(2)));
        Assert.Equal(new[] { false, false, true, false, false }, await Fired(Condition.When(close).CrossesAbove(2, CrossMode.Leave)));
        Assert.Equal(new[] { false, false, false, true, false }, await Fired(Condition.When(close).CrossesBelow(2)));
        Assert.Equal(new[] { false, false, false, false, true }, await Fired(Condition.When(close).CrossesBelow(2, CrossMode.Leave)));
    }

    [Fact]
    public async Task PayloadsCarryTheSignalIdAndNamesCarryTheIndicatorsParameters()
    {
        // Sma(2) is first defined on the second bar, so the run is warmed up from there; the cross needs a bar
        // before the one it fires on, and only the last bar of a history is dispatched.
        var bars = new[] { 1d, 1, 3 }
            .Select((close, i) => new Bar(new DateTime(2024, 1, 1).AddDays(i), close, close, close, close, 1)).ToArray();
        var fast = Condition.When(new Sma(1)).CrossesAbove(2);
        var slow = Condition.When(new Sma(2)).IsAbove(1);
        // Without the parameters both of these were "Sma above 1".
        Assert.NotEqual(Condition.When(new Sma(1)).IsAbove(1).Name, Condition.When(new Sma(2)).IsAbove(1).Name);
        Assert.Contains("Sma(1)", fast.Name);
        Assert.Contains("Sma(2)", slow.Name);

        var channel = new RecordingChannel();
        using var run = await new StockIndicatorBuilder().ConfigureSource(Bars.From(bars)).ConfigureSignals(slow, fast)
            .ConfigureNotifications(n => n.AddChannel(channel)).BuildAsync();

        var fastEvent = Assert.Single(channel.Received, e => ReferenceEquals(e.Signal, fast));
        Assert.Equal(2, fastEvent.SignalId);
        foreach (var payload in new[] { WebhookNotificationChannel.Payload(fastEvent), WebSocketNotificationChannel.Payload(fastEvent) })
        {
            using var json = JsonDocument.Parse(payload);
            Assert.Equal(2, json.RootElement.GetProperty("signalId").GetInt32());
            Assert.Equal(fast.Name, json.RootElement.GetProperty("signal").GetString());
            Assert.Equal(3d, json.RootElement.GetProperty("value").GetDouble());
            Assert.True(json.RootElement.TryGetProperty("timestamp", out _));
        }

        using var socket = JsonDocument.Parse(WebSocketNotificationChannel.Payload(fastEvent));
        Assert.Equal("signal", socket.RootElement.GetProperty("type").GetString());
    }

    private sealed class RecordingChannel : INotificationChannel
    {
        public List<NotificationEvent> Received { get; } = new();

        public Task NotifyAsync(NotificationEvent notification, CancellationToken cancellationToken = default)
        {
            Received.Add(notification);
            return Task.CompletedTask;
        }
    }
}
