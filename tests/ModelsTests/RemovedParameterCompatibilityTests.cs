using System.ComponentModel;
using System.Reflection;
using FluentAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using OoplesFinance.StockIndicators.Indicators;
using OoplesFinance.StockIndicators.Tests.Unit.ValidationTests;

namespace OoplesFinance.StockIndicators.Tests.Unit.ModelsTests;

/// <summary>
/// Generated indicator types leave off the options marked "Has no effect". Their constructors used to take
/// those values, so a call written against the old constructor could bind its later arguments to the
/// parameters that moved up and compile into a different indicator. The old constructor is kept, hidden and
/// marked as an error, so such a call fails to compile and says what to write instead.
/// </summary>
public sealed class RemovedParameterCompatibilityTests
{
    private static readonly Assembly Library = typeof(IndicatorBase).Assembly;

    private static IEnumerable<(Type Indicator, ParameterInfo[] Before, int FirstRemoved)> TypesThatLostParameters()
    {
        foreach (var indicator in Library.GetExportedTypes())
        {
            if (!indicator.IsClass || indicator.IsAbstract
                || !typeof(IBuiltInIndicator).IsAssignableFrom(indicator))
            {
                continue;
            }

            var options = Library.GetTypes().FirstOrDefault(t => t.Name == indicator.Name + "SpecOptions");
            if (options is null)
            {
                continue;
            }

            var removed = new HashSet<string>(
                options.GetProperties()
                    .Where(p => p.GetCustomAttribute<ObsoleteAttribute>()?.Message?.StartsWith("Has no effect",
                        StringComparison.Ordinal) == true)
                    .Select(p => p.Name),
                StringComparer.OrdinalIgnoreCase);
            if (removed.Count == 0)
            {
                continue;
            }

            var widest = options.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
            var before = widest.GetParameters();
            var first = Array.FindIndex(before, p => removed.Contains(p.Name ?? string.Empty));
            if (first < 0)
            {
                continue;
            }

            yield return (indicator, before, first);
        }
    }

    private static ConstructorInfo? Legacy(Type indicator, ParameterInfo[] before) =>
        indicator.GetConstructors().FirstOrDefault(c =>
        {
            var parameters = c.GetParameters();
            return parameters.Length >= before.Length
                && before.Select((p, i) => p.Name == parameters[i].Name
                    && (parameters[i].ParameterType == p.ParameterType
                        || parameters[i].ParameterType == typeof(IMovingAverage))).All(match => match);
        });

    [Fact]
    public void EveryConstructorThatLostAParameterIsStillThereAsAHiddenCompileError()
    {
        var checkedTypes = 0;
        foreach (var (indicator, before, _) in TypesThatLostParameters())
        {
            checkedTypes++;
            var legacy = Legacy(indicator, before);
            legacy.Should().NotBeNull("{0} must keep its constructor taking ({1})", indicator.Name,
                string.Join(", ", before.Select(p => p.ParameterType.Name + " " + p.Name)));
            if (legacy is null)
            {
                continue;
            }

            var obsolete = legacy.GetCustomAttribute<ObsoleteAttribute>();
            obsolete.Should().NotBeNull(indicator.Name);
            obsolete?.IsError.Should().BeTrue(indicator.Name);
            obsolete?.Message.Should().Contain("new " + indicator.Name + "(", indicator.Name);
            legacy.GetCustomAttribute<EditorBrowsableAttribute>()?.State
                .Should().Be(EditorBrowsableState.Never, indicator.Name);
        }

        checkedTypes.Should().BeGreaterThan(0);
    }

    [Fact]
    public void ACallThatReachedARemovedParameterNoLongerCompiles()
    {
        var silent = new List<string>();
        var references = StreamingStateAnalyzerTests.PlatformReferences();
        foreach (var (indicator, before, first) in TypesThatLostParameters())
        {
            var legacy = Legacy(indicator, before);
            if (legacy is null)
            {
                continue;
            }

            var parameters = legacy.GetParameters();
            for (var count = first + 1; count <= before.Length; count++)
            {
                var arguments = string.Join(", ", parameters.Take(count).Select(p =>
                    "default(" + Name(p.ParameterType) + ")"));
                var call = "new global::" + indicator.FullName + "(" + arguments + ")";
                var source = "public static class Probe { public static object Make() => " + call + "; }";
                var compilation = CSharpCompilation.Create("Probe" + Guid.NewGuid().ToString("N"),
                    new[] { CSharpSyntaxTree.ParseText(source) }, references,
                    new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
                if (!compilation.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error))
                {
                    silent.Add(call);
                }
            }
        }

        silent.Should().BeEmpty("a call written for the old constructor must not compile against the new one");
    }

    private static string Name(Type type)
    {
        var underlying = Nullable.GetUnderlyingType(type);
        if (underlying is not null)
        {
            return Name(underlying) + "?";
        }

        return "global::" + (type.FullName ?? type.Name).Replace('+', '.');
    }
}
