using System.ComponentModel;
using System.Reflection;
using FluentAssertions;
using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Builder.Catalogs;
using OoplesFinance.StockIndicators.Builder.Compute;
using OoplesFinance.StockIndicators.Builder.Specs;
using OoplesFinance.StockIndicators.Enums;
using OoplesFinance.StockIndicators.Models;
using OoplesFinance.StockIndicators.Streaming;

namespace OoplesFinance.StockIndicators.Tests.Unit.ModelsTests;

/// <summary>The output map is read-only, a cast number is refused, and an explicit output beats an alias.</summary>
public sealed class OutputEnumReviewTests
{
    private static StockData Data(int count)
    {
        var closes = Enumerable.Range(0, count).Select(i => 100 + (5 * Math.Sin(i * .37)) + (.25 * i)).ToArray();
        var start = new DateTime(2021, 1, 4, 14, 30, 0, DateTimeKind.Utc);
        return new StockData(closes, closes.Select(c => c + 1), closes.Select(c => c - 1), closes,
            closes.Select(_ => 1000d), closes.Select((_, i) => start.AddMinutes(i)));
    }

    [Fact]
    public void ThePublishedOutputsCannotBeRewrittenByACaller()
    {
        var outputs = GeneratedIndicatorOutputs.OutputsFor(IndicatorName.BollingerBands);
        outputs.Should().NotBeEmpty();
        (outputs is IndicatorOutput[]).Should().BeFalse("a caller could cast it back and rewrite every run's map");
        ((ICollection<IndicatorOutput>)outputs).IsReadOnly.Should().BeTrue();
        GeneratedIndicatorOutputs.OutputsFor((IndicatorName)int.MaxValue).Should().BeEmpty();
    }

    [Fact]
    public void APrimaryOutputThatIsNotAMemberIsRefused()
    {
        var act = () => new PrimaryOutputAttribute((IndicatorOutput)(-1));
        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Theory]
    [InlineData(IndicatorOutput.Macd)]
    [InlineData(IndicatorOutput.Signal)]
    [InlineData(IndicatorOutput.Histogram)]
    public void AnExplicitOutputOnAMacdAliasIsTheOneComputed(IndicatorOutput output)
    {
        var data = Data(120);
        using var context = new ComputeContext();
        double[] Line(IIndicatorSpecOptions options)
        {
            using var buffer = IndicatorCompute.TryComputeFast(data, new IndicatorSpec(IndicatorName.MovingAverageConvergenceDivergence, options, output), context)
                ?? throw new InvalidOperationException("no fast route");
            return buffer.ToArray();
        }

        var reference = Line(new MacdLineSpecOptions(12, 26));
        Line(new MacdSignalSpecOptions(12, 26, 9)).Should().Equal(reference);
        Line(new MacdHistogramSpecOptions(12, 26, 9)).Should().Equal(reference);
    }

    [Fact]
    public void EachMembersValueFollowsItsKeyAlone()
    {
        // FNV-1a over the key, folded to 31 bits: adding a key elsewhere must never renumber this one.
        static int Fnv(string key)
        {
            unchecked
            {
                var hash = 2166136261u;
                foreach (var character in key)
                {
                    hash ^= character;
                    hash *= 16777619u;
                }

                return (int)((hash >> 31) ^ (hash & 0x7FFFFFFFu));
            }
        }

        var members = Enum.GetValues(typeof(IndicatorOutput)).Cast<IndicatorOutput>().ToArray();
        members.Should().NotBeEmpty();
        foreach (var member in members)
        {
            ((int)member).Should().Be(Fnv(member.ToKey()), member.ToString());
            IndicatorOutputExtensions.TryParseKey(member.ToKey(), out var back).Should().BeTrue();
            back.Should().Be(member);
        }

        members.Select(m => (int)m).Should().OnlyHaveUniqueItems();
        var notAMember = () => ((IndicatorOutput)(-1)).ToKey();
        notAMember.Should().Throw<ArgumentOutOfRangeException>();
    }

    public static IEnumerable<object[]> RemovedStringSignatures() => new[]
    {
        new object[] { typeof(IndicatorSpec), ".ctor", new[] { typeof(IndicatorName), typeof(IIndicatorSpecOptions), typeof(string) } },
        new object[] { typeof(IndicatorSpecs), nameof(IndicatorSpecs.Macd), new[] { typeof(int), typeof(int), typeof(int), typeof(string) } },
        new object[] { typeof(IndicatorSpecs), nameof(IndicatorSpecs.BollingerBands), new[] { typeof(int), typeof(double), typeof(string) } },
        new object[] { typeof(IndicatorSpecs), nameof(IndicatorSpecs.Stochastic), new[] { typeof(int), typeof(int), typeof(string) } },
        new object[] { typeof(IndicatorSpecs), nameof(IndicatorSpecs.Aroon), new[] { typeof(int), typeof(string) } },
        new object[] { typeof(IndicatorSpecs), nameof(IndicatorSpecs.Create), new[] { typeof(IndicatorName), typeof(IIndicatorSpecOptions), typeof(string) } },
        new object[] { typeof(IndicatorCatalog), nameof(IndicatorCatalog.Calculate), new[] { typeof(IndicatorName), typeof(string), typeof(object[]), typeof(SeriesHandle?), typeof(IndicatorKey?) } },
        new object[] { typeof(IndicatorCatalog), nameof(IndicatorCatalog.SectorRotationModel), new[] { typeof(SeriesHandle), typeof(string), typeof(int), typeof(int), typeof(SeriesHandle?), typeof(IndicatorKey?) } },
        new object[] { typeof(PrimaryOutputAttribute), ".ctor", new[] { typeof(string) } },
        new object[] { typeof(IndicatorSpec), "get_OutputKey", Type.EmptyTypes },
        new object[] { typeof(IndicatorKey), "get_OutputKey", Type.EmptyTypes },
        new object[] { typeof(PrimaryOutputAttribute), "get_OutputKey", Type.EmptyTypes },
        new object[] { typeof(IndicatorKey), ".ctor", new[] { typeof(IndicatorName), typeof(string) } },
        new object[] { typeof(IndicatorKey), nameof(IndicatorKey.From), new[] { typeof(IndicatorName), typeof(string) } },
        new object[] { typeof(GeneratedIndicatorOutputs), "Publishes", new[] { typeof(IndicatorName), typeof(string) } },
        new object[] { typeof(GeneratedIndicatorOutputs), "KeysFor", new[] { typeof(IndicatorName) } },
    };

    [Theory]
    [MemberData(nameof(RemovedStringSignatures))]
    public void EveryStringSignatureIsStillThereAsAHiddenCompileError(Type type, string name, Type[] parameters)
    {
        MethodBase? member = name == ".ctor"
            ? type.GetConstructor(parameters)
            : type.GetMethod(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static, null, parameters, null);
        member.Should().NotBeNull("{0}.{1} must keep its old signature so existing binaries still bind", type.Name, name);

        // A property's attributes sit on the property, not its getter.
        MemberInfo? declared = name.StartsWith("get_", StringComparison.Ordinal)
            ? type.GetProperty(name.Substring(4))
            : member;
        var obsolete = declared?.GetCustomAttribute<ObsoleteAttribute>();
        obsolete.Should().NotBeNull();
        obsolete?.IsError.Should().BeTrue("an old call must fail to compile rather than run");
        obsolete?.Message.Should().Contain("IndicatorOutput", "the message must name the call to write instead");
        declared?.GetCustomAttribute<EditorBrowsableAttribute>()?.State.Should().Be(EditorBrowsableState.Never);
    }

    [Fact]
    public void ABinaryCallingAStringSignatureStillGetsTheSameSpec()
    {
        var legacy = typeof(IndicatorSpecs).GetMethod(nameof(IndicatorSpecs.Macd),
            new[] { typeof(int), typeof(int), typeof(int), typeof(string) });
        var spec = (IndicatorSpec?)legacy?.Invoke(null, new object[] { 12, 26, 9, IndicatorOutput.Signal.ToKey() });
        spec?.Output.Should().Be(IndicatorOutput.Signal);
        var unknown = () => legacy?.Invoke(null, new object[] { 12, 26, 9, "NoSuchOutput" });
        unknown.Should().Throw<TargetInvocationException>().WithInnerException<ArgumentException>();
    }

    [Fact]
    public void TwoKeysWithOneValueAreOneErrorAndTheRestIsStillEmitted()
    {
        // "K459e" and "K9458" fold to the same 31-bit FNV value. Stopping at the collision dropped the whole enum,
        // burying the one real error under an error for every member referenced anywhere in the library.
        const string source = """
            using System.Collections.Generic;
            namespace Probe
            {
                public enum IndicatorName { None, First, Second }
                public class StockData
                {
                    public IndicatorName IndicatorName { get; set; }
                    public void SetOutputValues(System.Func<Dictionary<string, List<double>>> outputs) { }
                }
                public static class Calculations
                {
                    public static StockData CalculateFirst(this StockData data)
                    {
                        var a = new List<double>(); var b = new List<double>();
                        data.SetOutputValues(() => new Dictionary<string, List<double>> { { "K459e", a }, { "Other", b } });
                        data.IndicatorName = IndicatorName.First;
                        return data;
                    }
                    public static StockData CalculateSecond(this StockData data)
                    {
                        var c = new List<double>();
                        data.SetOutputValues(() => new Dictionary<string, List<double>> { { "K9458", c } });
                        data.IndicatorName = IndicatorName.Second;
                        return data;
                    }
                }
            }
            """;
        var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("OoplesFinance.StockIndicators",
            new[] { Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(source) },
            new[] { Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(typeof(object).Assembly.Location) },
            new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        var driver = Microsoft.CodeAnalysis.CSharp.CSharpGeneratorDriver
            .Create(new OoplesFinance.StockIndicators.SourceGeneration.IndicatorOutputMapGenerator())
            .RunGenerators(compilation);
        var result = driver.GetRunResult();

        result.Diagnostics.Select(d => d.Id).Should().Equal(new[] { "SI0008" }, "one collision is one error");
        var generated = string.Join("\n", result.GeneratedTrees.Select(t => t.GetText().ToString()));
        generated.Should().Contain("\"K459e\"").And.Contain("\"Other\"", "the keys that did not collide are still emitted");
        generated.Should().NotContain("K9458", "the second key is refused, not written as a member sharing a value");
    }

    [Fact]
    public void ABinaryCallingTheStringKeyLabelStillGetsTheSameLabel()
    {
        var ctor = typeof(IndicatorKey).GetConstructor(new[] { typeof(IndicatorName), typeof(string) });
        var from = typeof(IndicatorKey).GetMethod(nameof(IndicatorKey.From), new[] { typeof(IndicatorName), typeof(string) });
        var macd = IndicatorName.MovingAverageConvergenceDivergence;

        // An old caller that omitted the key passed the default, null: the indicator's own series.
        var primary = (IndicatorKey?)ctor?.Invoke(new object?[] { macd, null });
        primary.Should().Be(new IndicatorKey(macd));
        var signal = (IndicatorKey?)from?.Invoke(null, new object?[] { macd, IndicatorOutput.Signal.ToKey() });
        signal.Should().Be(IndicatorKey.MacdSignal);

        var unpublished = () => ctor?.Invoke(new object?[] { macd, IndicatorOutput.UpperBand.ToKey() });
        unpublished.Should().Throw<TargetInvocationException>().WithInnerException<ArgumentException>();
        var unknown = () => from?.Invoke(null, new object?[] { macd, "NoSuchOutput" });
        unknown.Should().Throw<TargetInvocationException>().WithInnerException<ArgumentException>();
    }

    [Fact]
    public void ABinaryReadingTheStringMapGetsTheSameKeysInTheSameOrder()
    {
        var keysFor = typeof(GeneratedIndicatorOutputs).GetMethod("KeysFor", new[] { typeof(IndicatorName) });
        var publishes = typeof(GeneratedIndicatorOutputs).GetMethod("Publishes", new[] { typeof(IndicatorName), typeof(string) });
        var name = IndicatorName.BollingerBands;

        var keys = (IReadOnlyList<string>?)keysFor?.Invoke(null, new object[] { name });
        keys.Should().Equal(GeneratedIndicatorOutputs.OutputsFor(name).Select(o => o.ToKey()));
        (keys is string[]).Should().BeFalse("the legacy list must be as read-only as the enum one");
        publishes?.Invoke(null, new object?[] { name, IndicatorOutput.UpperBand.ToKey() }).Should().Be(true);
        publishes?.Invoke(null, new object?[] { name, IndicatorOutput.Signal.ToKey() }).Should().Be(false);
        publishes?.Invoke(null, new object?[] { name, "NoSuchOutput" }).Should().Be(false);
        publishes?.Invoke(null, new object?[] { name, null }).Should().Be(false);
    }

    [Fact]
    public void ANullKeyIsNotParsedAndDoesNotThrow()
    {
        IndicatorOutputExtensions.TryParseKey(null, out var output).Should().BeFalse();
        output.Should().Be(default(IndicatorOutput));
    }

    [Fact]
    public void ZeroIsNotAnOutput()
    {
        // Values are hashes of the keys, so default(IndicatorOutput) must not silently name one.
        Enum.IsDefined(typeof(IndicatorOutput), default(IndicatorOutput)).Should().BeFalse();
        var toKey = () => default(IndicatorOutput).ToKey();
        toKey.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void TheStringSpecConstructorStillReportsMissingOptionsFirst()
    {
        var ctor = typeof(IndicatorSpec).GetConstructor(new[] { typeof(IndicatorName), typeof(IIndicatorSpecOptions), typeof(string) });
        var call = () => ctor?.Invoke(new object?[] { IndicatorName.BollingerBands, null, "NoSuchOutput" });
        call.Should().Throw<TargetInvocationException>().WithInnerException<ArgumentNullException>()
            .Which.ParamName.Should().Be("options");
    }

    [Fact]
    public void TwoKeysWithOneMemberNameAreOneErrorAndTheRestIsStillEmitted()
    {
        // "A+" and "APlus" both become IndicatorOutput.APlus.
        const string source = """
            using System.Collections.Generic;
            namespace Probe
            {
                public enum IndicatorName { None, First }
                public class StockData
                {
                    public IndicatorName IndicatorName { get; set; }
                    public void SetOutputValues(System.Func<Dictionary<string, List<double>>> outputs) { }
                }
                public static class Calculations
                {
                    public static StockData CalculateFirst(this StockData data)
                    {
                        var a = new List<double>(); var b = new List<double>(); var c = new List<double>();
                        data.SetOutputValues(() => new Dictionary<string, List<double>> { { "A+", a }, { "APlus", b }, { "Other", c } });
                        data.IndicatorName = IndicatorName.First;
                        return data;
                    }
                }
            }
            """;
        var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("OoplesFinance.StockIndicators",
            new[] { Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(source) },
            new[] { Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(typeof(object).Assembly.Location) },
            new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        var result = Microsoft.CodeAnalysis.CSharp.CSharpGeneratorDriver
            .Create(new OoplesFinance.StockIndicators.SourceGeneration.IndicatorOutputMapGenerator())
            .RunGenerators(compilation)
            .GetRunResult();

        result.Diagnostics.Select(d => d.Id).Should().Equal(new[] { "SI0007" }, "one collision is one error");
        var generated = string.Join("\n", result.GeneratedTrees.Select(t => t.GetText().ToString()));
        generated.Should().Contain("\"Other\"", "the keys that did not collide are still emitted");
        (generated.Contains("\"A+\"") ^ generated.Contains("\"APlus\"")).Should().BeTrue("exactly one of the two keys is kept");
    }
}
