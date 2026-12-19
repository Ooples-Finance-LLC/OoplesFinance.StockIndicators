using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;

namespace OoplesFinance.StockIndicators.SourceGeneration;

/// <summary>
/// Emits every output key an indicator publishes, in publication order, read out of the calculations
/// themselves.
/// </summary>
/// <remarks>
/// <para>
/// The map this replaces was written by hand and covered about twenty-five of seven hundred indicators.
/// Everything else fell through to a guess - a request for a signal line became the literal string
/// "Signal" - and when that key did not exist the caller silently returned the primary series instead.
/// So a result with three distinct bands handed back the same band three times, with nothing to
/// indicate anything had gone wrong. Alligator, Gator, Aroon, Elder Ray and Trix all behaved that way.
/// </para>
/// <para>
/// Reading the keys from the <c>SetOutputValues</c> calls removes the guess: an indicator publishes a
/// key or it does not, and a caller naming one it does not publish is told so.
/// </para>
/// <para>
/// This used to assign those keys to the six members of an <c>IndicatorOutput</c> enum by position, and
/// stopped once they ran out. An indicator publishing more than six keys had the rest unaddressable -
/// CamarillaPivotPoints publishes seventeen - and the slot names stopped describing the series well
/// before that ceiling, so <c>UpperBand</c> could answer with a lower channel line. Every published key
/// is now emitted under its own name. See issue #219.
/// </para>
/// <para>
/// The names are emitted as members of a generated <c>IndicatorOutput</c> enum - every key, not six slots -
/// so the library's own references to an output are checked by the compiler against what the calculations
/// publish, and a key that drifts is a build break rather than a silent fallback.
/// </para>
/// </remarks>
[Generator]
public class IndicatorOutputMapGenerator : IIncrementalGenerator
{
    /// <summary>SI0007: two published keys would share one <c>IndicatorOutput</c> member.</summary>
    internal static readonly DiagnosticDescriptor OutputNameCollision = new(
        id: "SI0007",
        title: "Published output keys collide as member names",
        messageFormat: "Output keys '{0}' and '{1}' both become IndicatorOutput.{2}; rename one of them",
        category: "IndicatorOutputs",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    /// <summary>SI0008: two published keys would share one <c>IndicatorOutput</c> value.</summary>
    internal static readonly DiagnosticDescriptor OutputValueCollision = new(
        id: "SI0008",
        title: "Published output keys collide as member values",
        messageFormat: "Output keys '{0}' and '{1}' both hash to IndicatorOutput value {2}; rename one of them",
        category: "IndicatorOutputs",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    /// <summary>
    /// The stored value of the <c>IndicatorOutput</c> member for a published key: FNV-1a over the key's
    /// UTF-16 code units, folded to 31 bits so it is never negative.
    /// </summary>
    /// <remarks>
    /// The value follows the key alone. Numbering members by sort order meant a key added anywhere but the
    /// end shifted every value after it, so a value persisted or compiled into another assembly as a
    /// constant came back as a different output after an upgrade.
    /// </remarks>
    internal static int StableValue(string key)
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

    /// <summary>
    /// The <c>IndicatorOutput</c> member a published key is written as.
    /// </summary>
    /// <remarks>
    /// Signs are spelled out rather than dropped: CamarillaPivotPoints-style channels publish both Ch+1 and
    /// Ch-1, and dropping the sign would make them one member. A key starting with a digit is prefixed,
    /// since a member cannot.
    /// </remarks>
    public static string MemberName(string key)
    {
        var builder = new StringBuilder(key.Length + 8);
        foreach (var character in key)
        {
            if (char.IsLetterOrDigit(character) || character == '_')
            {
                builder.Append(character);
            }
            else if (character == '+')
            {
                builder.Append("Plus");
            }
            else if (character == '-')
            {
                builder.Append("Minus");
            }
            else if (character == '%')
            {
                builder.Append("Percent");
            }
        }

        var text = builder.ToString();
        if (text.Length == 0 || char.IsDigit(text[0]))
        {
            text = "Output" + text;
        }

        return char.ToUpperInvariant(text[0]) + text.Substring(1);
    }

    private static string Escape(string text) =>
        text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var indicators = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: static (node, _) => IsCandidateMethod(node),
                transform: static (ctx, _) => Extract(ctx.Node))
            .Where(static x => x is not null)
            .Collect();

        // The indicators that hand their name and keys to a shared helper instead of naming them here.
        // Extract cannot see those: the helper's body names a parameter and the callers' bodies name
        // nothing, so the join has to happen once everything has been collected. See issue #199.
        var helperRouted = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: static (node, _) => HelperRoutedOutputs.IsCandidate(node),
                transform: static (ctx, _) => HelperRoutedOutputs.Read(ctx))
            .Where(static x => x is not null)
            .Collect();

        // Guarded for the same reason as the accessors: this generator ships in the package and runs
        // in consumer compilations too, where emitting GeneratedIndicatorOutputs again would collide
        // with the copy already compiled into this library.
        var guarded = context.CompilationProvider.Combine(indicators).Combine(helperRouted);

        context.RegisterSourceOutput(guarded, static (spc, source) =>
        {
            if (source.Left.Left.AssemblyName != "OoplesFinance.StockIndicators")
            {
                return;
            }

            Emit(spc, source.Left.Right, source.Right);
        });
    }

    /// <summary>
    /// Whether this node is an indicator calculation whose published outputs can be read.
    /// </summary>
    /// <remarks>Shared with the catalog generator so both read the same source of truth.</remarks>
    public static bool IsCalculationMethod(SyntaxNode node) => IsCandidateMethod(node);

    /// <inheritdoc cref="Extract"/>
    public static PublishedOutputs? ReadPublishedOutputs(SyntaxNode node) => Extract(node);

    private static bool IsCandidateMethod(SyntaxNode node) =>
        node is MethodDeclarationSyntax method
        && method.Identifier.Text.StartsWith("Calculate", StringComparison.Ordinal)
        && method.Body is not null;

    /// <summary>
    /// One indicator and the output names it publishes, in the order it publishes them.
    /// </summary>
    public sealed class PublishedOutputs
    {
        public string IndicatorName { get; set; } = string.Empty;

        public List<string> Keys { get; } = new List<string>();

    /// <summary>
    /// The key of the series the calculation marks as its own with <c>SetCustomValues</c>, or empty when it
    /// marks none. This is what an indicator stands for when one of its outputs has to answer for it, and it
    /// is not always the first key published or the one named after the type.
    /// </summary>
    public string PrimaryKey { get; set; } = string.Empty;
    }

    private static PublishedOutputs? Extract(SyntaxNode node)
    {
        var method = (MethodDeclarationSyntax)node;
        var body = method.Body;
        if (body is null)
        {
            return null;
        }

        string? indicatorName = null;
        foreach (var assignment in body.DescendantNodes().OfType<AssignmentExpressionSyntax>())
        {
            if (assignment.Left is MemberAccessExpressionSyntax left
                && left.Name.Identifier.Text == "IndicatorName"
                && assignment.Right is MemberAccessExpressionSyntax right
                && right.Expression is IdentifierNameSyntax enumName
                && enumName.Identifier.Text == "IndicatorName")
            {
                indicatorName = right.Name.Identifier.Text;
                break;
            }
        }

        if (indicatorName is null || indicatorName == "None")
        {
            return null;
        }

        var result = new PublishedOutputs { IndicatorName = indicatorName };
        var keyOfSeries = new Dictionary<string, string>(StringComparer.Ordinal);
        string? customSeries = null;

        foreach (var invocation in body.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var isSetOutputs = invocation.Expression switch
            {
                MemberAccessExpressionSyntax member => member.Name.Identifier.Text == "SetOutputValues",
                IdentifierNameSyntax identifier => identifier.Identifier.Text == "SetOutputValues",
                _ => false
            };

            if (!isSetOutputs)
            {
                continue;
            }

            foreach (var initializer in invocation.DescendantNodes().OfType<InitializerExpressionSyntax>())
            {
                foreach (var element in initializer.Expressions)
                {
                    if (element is InitializerExpressionSyntax entry
                        && entry.Expressions.Count > 0
                        && entry.Expressions[0] is LiteralExpressionSyntax literal
                        && literal.IsKind(SyntaxKind.StringLiteralExpression))
                    {
                        var key = literal.Token.ValueText;
                        if (key.Length > 0 && !result.Keys.Contains(key))
                        {
                            result.Keys.Add(key);
                        }

                        // The list each key is published from, so the one SetCustomValues marks can be
                        // named. A calculation may reassign the list before publishing it - the pivots
                        // project theirs onto bars - but the identifier stays the same.
                        if (key.Length > 0 && entry.Expressions.Count > 1
                            && entry.Expressions[1] is IdentifierNameSyntax series)
                        {
                            keyOfSeries[series.Identifier.Text] = key;
                        }
                    }
                }
            }
        }

        // SetCustomValues names the series the indicator stands for. Reading it here is what lets the type
        // generator give that member the Value name, rather than guessing from the type name - which only
        // ever matched where a key happened to be spelled like its indicator.
        foreach (var invocation in body.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var isSetCustom = invocation.Expression switch
            {
                MemberAccessExpressionSyntax member => member.Name.Identifier.Text == "SetCustomValues",
                IdentifierNameSyntax identifier => identifier.Identifier.Text == "SetCustomValues",
                _ => false
            };

            if (isSetCustom
                && invocation.ArgumentList.Arguments.Count > 0
                && invocation.ArgumentList.Arguments[0].Expression is IdentifierNameSyntax custom)
            {
                customSeries = custom.Identifier.Text;
                break;
            }
        }

        if (customSeries is not null && keyOfSeries.TryGetValue(customSeries, out var primaryKey))
        {
            result.PrimaryKey = primaryKey;
        }

        return result.Keys.Count > 0 ? result : null;
    }

    private static void Emit(SourceProductionContext context, ImmutableArray<PublishedOutputs?> items,
        ImmutableArray<HelperRoutedOutputs.Reading?> helperReadings)
    {
        // The routed indicators join in here rather than in Extract, which sees one method at a time and so
        // can never pair a helper's parameter with the literal its caller passed.
        var readings = new List<PublishedOutputs?>(items);
        readings.AddRange(HelperRoutedOutputs.Resolve(helperReadings));

        // One indicator can be published from more than one method; keep the richest set of keys.
        var byIndicator = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var item in readings)
        {
            if (item is null)
            {
                continue;
            }

            if (!byIndicator.TryGetValue(item.IndicatorName, out var existing) || item.Keys.Count > existing.Count)
            {
                byIndicator[item.IndicatorName] = item.Keys;
            }
        }

        if (byIndicator.Count == 0)
        {
            return;
        }

        // Every key any indicator publishes, once, under the member name callers write. A flat enum rather
        // than one per indicator: the indicator a key belongs to is checked where the two meet
        // (IndicatorKey, IndicatorSpec), and a single name lets the library's own tables - the arm targets,
        // the primary-output attributes, the fast-path dispatch - say which key they mean in a form the
        // compiler checks, instead of a string that drifts the moment a calculation renames its output.
        var allKeys = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var keys in byIndicator.Values)
        {
            foreach (var key in keys)
            {
                allKeys.Add(key);
            }
        }

        var memberOf = new Dictionary<string, string>(StringComparer.Ordinal);
        var keyOfMember = new Dictionary<string, string>(StringComparer.Ordinal);
        var keyOfValue = new Dictionary<int, string>();
        foreach (var key in allKeys.ToList())
        {
            var member = MemberName(key);
            if (keyOfMember.TryGetValue(member, out var other))
            {
                // Two keys that only differ in characters a member name cannot hold. Suffixing one would
                // make which key is which a matter of sort order, so the calculation has to rename instead.
                // The second key is left out and the rest still emitted: stopping here would drop the whole
                // enum and bury this one error under every reference to a member that no longer exists.
                context.ReportDiagnostic(Diagnostic.Create(OutputNameCollision, Location.None, key, other, member));
                allKeys.Remove(key);
                continue;
            }

            var value = StableValue(key);
            if (keyOfValue.TryGetValue(value, out var sharing))
            {
                context.ReportDiagnostic(Diagnostic.Create(OutputValueCollision, Location.None, key, sharing, value));
                allKeys.Remove(key);
                continue;
            }

            memberOf[key] = member;
            keyOfMember[member] = key;
            keyOfValue[value] = key;
        }

        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated/>");
        sb.AppendLine("#nullable enable");
        sb.AppendLine();
        sb.AppendLine("using System.Collections.Generic;");
        sb.AppendLine("using OoplesFinance.StockIndicators.Enums;");
        sb.AppendLine();
        sb.AppendLine("namespace OoplesFinance.StockIndicators.Enums");
        sb.AppendLine("{");
        sb.AppendLine("    /// <summary>");
        sb.AppendLine("    /// Every output any indicator publishes, read from the SetOutputValues calls in the calculations.");
        sb.AppendLine("    /// </summary>");
        sb.AppendLine("    /// <remarks>");
        sb.AppendLine("    /// A member names an output, not an indicator's output: which indicators publish it is");
        sb.AppendLine("    /// <c>GeneratedIndicatorOutputs.Publishes</c>, and pairing a member with an indicator that does");
        sb.AppendLine("    /// not publish it is refused where the pair is made rather than answered with another series.");
        sb.AppendLine("    /// </remarks>");
        sb.AppendLine("    public enum IndicatorOutput");
        sb.AppendLine("    {");
        foreach (var key in allKeys)
        {
            sb.AppendLine($"        /// <summary>Published as <c>{Escape(key)}</c>.</summary>");
            sb.AppendLine($"        {memberOf[key]} = {StableValue(key)},");
        }

        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine("    /// <summary>The published key behind each <see cref=\"IndicatorOutput\"/>.</summary>");
        sb.AppendLine("    public static class IndicatorOutputExtensions");
        sb.AppendLine("    {");
        // Looked up by value, not indexed: the values are hashes of the keys, not positions.
        sb.AppendLine("        private static readonly Dictionary<IndicatorOutput, string> KeyOf = new()");
        sb.AppendLine("        {");
        foreach (var key in allKeys)
        {
            // The decoded key, written back as a literal: a quote, backslash or line break in it must not end
            // the string or change which key the lookup finds.
            sb.AppendLine("            { IndicatorOutput." + memberOf[key] + ", "
                + Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(key, quote: true) + " },");
        }

        sb.AppendLine("        };");
        sb.AppendLine();
        sb.AppendLine("        private static readonly Dictionary<string, IndicatorOutput> ByKey = CreateByKey();");
        sb.AppendLine();
        sb.AppendLine("        /// <summary>The key the output is published under in an indicator's output values.</summary>");
        sb.AppendLine("        /// <exception cref=\"System.ArgumentOutOfRangeException\">The value is not a member.</exception>");
        sb.AppendLine("        public static string ToKey(this IndicatorOutput output) =>");
        sb.AppendLine("            KeyOf.TryGetValue(output, out var key)");
        sb.AppendLine("                ? key");
        sb.AppendLine("                : throw new System.ArgumentOutOfRangeException(nameof(output), output, \"Not an indicator output.\");");
        sb.AppendLine();
        sb.AppendLine("        /// <summary>The output published under this key, if any indicator publishes one.</summary>");
        sb.AppendLine("        public static bool TryParseKey(string? key, out IndicatorOutput output)");
        sb.AppendLine("        {");
        sb.AppendLine("            // A Try method answers false for a null key rather than throwing.");
        sb.AppendLine("            if (key is null)");
        sb.AppendLine("            {");
        sb.AppendLine("                output = default;");
        sb.AppendLine("                return false;");
        sb.AppendLine("            }");
        sb.AppendLine();
        sb.AppendLine("            return ByKey.TryGetValue(key, out output);");
        sb.AppendLine("        }");
        sb.AppendLine();
        sb.AppendLine("        private static Dictionary<string, IndicatorOutput> CreateByKey()");
        sb.AppendLine("        {");
        sb.AppendLine("            var byKey = new Dictionary<string, IndicatorOutput>(KeyOf.Count, System.StringComparer.Ordinal);");
        sb.AppendLine("            foreach (var pair in KeyOf)");
        sb.AppendLine("            {");
        sb.AppendLine("                byKey[pair.Value] = pair.Key;");
        sb.AppendLine("            }");
        sb.AppendLine();
        sb.AppendLine("            return byKey;");
        sb.AppendLine("        }");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("namespace OoplesFinance.StockIndicators.Builder");
        sb.AppendLine("{");
        sb.AppendLine("    /// <summary>");
        sb.AppendLine("    /// Every output each indicator publishes, read from the SetOutputValues calls in the");
        sb.AppendLine("    /// calculations themselves.");
        sb.AppendLine("    /// </summary>");
        sb.AppendLine("    /// <remarks>");
        sb.AppendLine("    /// An output that is absent here is one the indicator does not publish. Callers must treat that");
        sb.AppendLine("    /// as an error rather than substituting the primary series - doing so is what made");
        sb.AppendLine("    /// Alligator, Gator, Aroon, Elder Ray and Trix hand back the same series for every band.");
        sb.AppendLine("    /// </remarks>");
        sb.AppendLine("    public static class GeneratedIndicatorOutputs");
        sb.AppendLine("    {");
        // Handed out read-only. KeysFor used to return the array itself, which a caller could cast back and
        // rewrite under every run and every spec check that reads it.
        sb.AppendLine("        private static readonly Dictionary<IndicatorName, IReadOnlyList<IndicatorOutput>> Map = new()");
        sb.AppendLine("        {");

        var pairs = 0;
        foreach (var kvp in byIndicator)
        {
            var indicator = kvp.Key;
            // A key refused above (it collided) is left out rather than written as a member that does not exist.
            var keys = kvp.Value.Where(memberOf.ContainsKey).ToList();
            if (keys.Count == 0)
            {
                continue;
            }

            // Every key the indicator publishes, in publication order. This used to be squeezed into six
            // positional slots: a key matching a slot name claimed it, the rest filled whatever was free, and
            // anything past the sixth was dropped. That is what made the old slot UpperBand answer with Ch-2 -
            // a lower channel - for TimeAndMoneyChannel. Every key now has its own member. See #219.
            sb.AppendLine($"            {{ IndicatorName.{indicator}, System.Array.AsReadOnly(new[] {{ {string.Join(", ", keys.Select(k => "IndicatorOutput." + memberOf[k]))} }}) }},");
            pairs += keys.Count;
        }

        sb.AppendLine("        };");
        sb.AppendLine();
        sb.AppendLine($"        /// <summary>Number of published outputs known from the source: {pairs}.</summary>");
        sb.AppendLine($"        public static int Count => {pairs};");
        sb.AppendLine();
        sb.AppendLine("        /// <summary>Whether this indicator publishes this output.</summary>");
        sb.AppendLine("        public static bool Publishes(IndicatorName name, IndicatorOutput output) =>");
        sb.AppendLine("            Map.TryGetValue(name, out var outputs) && System.Linq.Enumerable.Contains(outputs, output);");
        sb.AppendLine();
        // The string signatures callers compiled against before the enum. A return type cannot be overloaded,
        // so the enum list has its own name and KeysFor keeps answering strings for existing binaries.
        sb.AppendLine("        /// <summary>Whether this indicator publishes an output under this key.</summary>");
        sb.AppendLine("        [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]");
        sb.AppendLine("        [System.Obsolete(\"Pass an IndicatorOutput: Publishes(name, IndicatorOutput.X).\", true)]");
        sb.AppendLine("        public static bool Publishes(IndicatorName name, string outputKey) =>");
        sb.AppendLine("            IndicatorOutputExtensions.TryParseKey(outputKey, out var output) && Publishes(name, output);");
        sb.AppendLine();
        sb.AppendLine("        /// <summary>Every output this indicator publishes, in publication order.</summary>");
        sb.AppendLine("        public static IReadOnlyList<IndicatorOutput> OutputsFor(IndicatorName name) =>");
        sb.AppendLine("            Map.TryGetValue(name, out var outputs) ? outputs : None;");
        sb.AppendLine();
        sb.AppendLine("        /// <summary>Every key this indicator publishes, in publication order.</summary>");
        sb.AppendLine("        [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]");
        sb.AppendLine("        [System.Obsolete(\"Call OutputsFor(name), which lists IndicatorOutput members; ToKey() gives each key.\", true)]");
        sb.AppendLine("        public static IReadOnlyList<string> KeysFor(IndicatorName name) =>");
        sb.AppendLine("            System.Array.AsReadOnly(System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Select(OutputsFor(name), output => output.ToKey())));");
        sb.AppendLine();
        sb.AppendLine("        private static readonly IReadOnlyList<IndicatorOutput> None = System.Array.AsReadOnly(System.Array.Empty<IndicatorOutput>());");
        sb.AppendLine("    }");
        sb.AppendLine("}");

        context.AddSource("GeneratedIndicatorOutputs.g.cs", SourceText.From(sb.ToString(), Encoding.UTF8));
    }
}
