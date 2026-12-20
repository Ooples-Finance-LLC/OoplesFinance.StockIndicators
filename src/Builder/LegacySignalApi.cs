using System.ComponentModel;
using OoplesFinance.StockIndicators.Builder.Catalogs;
using OoplesFinance.StockIndicators.Builder.Signals;
using OoplesFinance.StockIndicators.Models;

// The signal API released in v1.1.0, kept so code written for it says what to write now instead of failing to find
// a name. Every type and member here is hidden and a compile error, and throws if an old binary reaches it. The
// signals that replace it are values (Condition.When(...)) configured on the run; see MIGRATION.md, "Signals,
// notifications and auto-trading on the run".

namespace OoplesFinance.StockIndicators.Builder
{
    internal static class LegacySignalApi
    {
        internal const string Signals = "Signals are ISignal values now: build one with Condition.When(indicator)... and pass "
            + "it to ConfigureSignals(params ISignal[]); BuildAsync returns a run whose snapshots say which fired. "
            + "See MIGRATION.md, 'Signals, notifications and auto-trading on the run'.";

        internal const string Backtest = "A backtest is part of the run now: ConfigureBacktesting(options), then BuildAsync "
            + "and read run.Backtest. See MIGRATION.md, 'Signals, notifications and auto-trading on the run'.";

        internal const string Handle = "A signal is identified by the ISignal value itself now; pass that where a "
            + "SignalHandle was passed. See MIGRATION.md, 'Signals, notifications and auto-trading on the run'.";

        internal static NotSupportedException Removed(string replacement) => new(replacement);
    }

    /// <summary>Signal configuration from v1.1.0, replaced by <see cref="ISignal"/> values.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [Obsolete(LegacySignalApi.Signals, true)]
    public sealed class SignalOptions
    {
        /// <summary>The window a signal used to be evaluated over.</summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        [Obsolete(LegacySignalApi.Signals, true)]
        public SignalWindow? DefaultWindow
        {
            get => throw LegacySignalApi.Removed(LegacySignalApi.Signals);
            set => throw LegacySignalApi.Removed(LegacySignalApi.Signals);
        }
    }

    /// <summary>A signal window from v1.1.0, replaced by <see cref="ISignal"/> values.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [Obsolete(LegacySignalApi.Signals, true)]
    public readonly struct SignalWindow
    {
        /// <summary>Removed.</summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        [Obsolete(LegacySignalApi.Signals, true)]
        public SignalWindow(int bars, TimeSpan? duration = null, int? validityBars = null, TimeSpan? validityDuration = null) =>
            throw LegacySignalApi.Removed(LegacySignalApi.Signals);

        /// <summary>Removed.</summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        [Obsolete(LegacySignalApi.Signals, true)]
        public int Bars => throw LegacySignalApi.Removed(LegacySignalApi.Signals);

        /// <summary>Removed.</summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        [Obsolete(LegacySignalApi.Signals, true)]
        public TimeSpan? Duration => throw LegacySignalApi.Removed(LegacySignalApi.Signals);

        /// <summary>Removed.</summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        [Obsolete(LegacySignalApi.Signals, true)]
        public int? ValidityBars => throw LegacySignalApi.Removed(LegacySignalApi.Signals);

        /// <summary>Removed.</summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        [Obsolete(LegacySignalApi.Signals, true)]
        public TimeSpan? ValidityDuration => throw LegacySignalApi.Removed(LegacySignalApi.Signals);

        /// <summary>Removed.</summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        [Obsolete(LegacySignalApi.Signals, true)]
        public static SignalWindow FromBars(int bars) => throw LegacySignalApi.Removed(LegacySignalApi.Signals);

        /// <summary>Removed.</summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        [Obsolete(LegacySignalApi.Signals, true)]
        public static SignalWindow FromDuration(TimeSpan duration) => throw LegacySignalApi.Removed(LegacySignalApi.Signals);

        /// <summary>Removed.</summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        [Obsolete(LegacySignalApi.Signals, true)]
        public static SignalWindow Minutes(int minutes) => throw LegacySignalApi.Removed(LegacySignalApi.Signals);

        /// <summary>Removed.</summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        [Obsolete(LegacySignalApi.Signals, true)]
        public static SignalWindow Hours(int hours) => throw LegacySignalApi.Removed(LegacySignalApi.Signals);

        /// <summary>Removed.</summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        [Obsolete(LegacySignalApi.Signals, true)]
        public SignalWindow WithValidityBars(int bars) => throw LegacySignalApi.Removed(LegacySignalApi.Signals);

        /// <summary>Removed.</summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        [Obsolete(LegacySignalApi.Signals, true)]
        public SignalWindow WithValidityDuration(TimeSpan duration) => throw LegacySignalApi.Removed(LegacySignalApi.Signals);
    }

    /// <summary>A signal identifier from v1.1.0, replaced by the <see cref="ISignal"/> value itself.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [Obsolete(LegacySignalApi.Handle, true)]
    public readonly struct SignalHandle : IEquatable<SignalHandle>
    {
        /// <summary>Removed.</summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        [Obsolete(LegacySignalApi.Handle, true)]
        public SignalHandle(int id) => throw LegacySignalApi.Removed(LegacySignalApi.Handle);

        /// <summary>Removed.</summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        [Obsolete(LegacySignalApi.Handle, true)]
        public int Id => throw LegacySignalApi.Removed(LegacySignalApi.Handle);

        /// <summary>Removed.</summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        [Obsolete(LegacySignalApi.Handle, true)]
        public bool Equals(SignalHandle other) => throw LegacySignalApi.Removed(LegacySignalApi.Handle);

        /// <inheritdoc/>
        public override bool Equals(object? obj) => obj is SignalHandle;

        /// <inheritdoc/>
        public override int GetHashCode() => 0;

        /// <inheritdoc/>
        public override string ToString() => nameof(SignalHandle);

        /// <summary>Removed.</summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        [Obsolete(LegacySignalApi.Handle, true)]
        public static bool operator ==(SignalHandle left, SignalHandle right) => throw LegacySignalApi.Removed(LegacySignalApi.Handle);

        /// <summary>Removed.</summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        [Obsolete(LegacySignalApi.Handle, true)]
        public static bool operator !=(SignalHandle left, SignalHandle right) => throw LegacySignalApi.Removed(LegacySignalApi.Handle);
    }

    /// <summary>A signal trigger from v1.1.0, replaced by the conditions on <see cref="Condition"/>.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [Obsolete(LegacySignalApi.Signals, true)]
    public enum SignalTrigger
    {
        /// <summary>Removed.</summary>
        Above,

        /// <summary>Removed.</summary>
        Below,

        /// <summary>Removed.</summary>
        CrossesAbove,

        /// <summary>Removed.</summary>
        CrossesBelow,

        /// <summary>Removed.</summary>
        Between,

        /// <summary>Removed.</summary>
        Outside,

        /// <summary>Removed.</summary>
        Rising,

        /// <summary>Removed.</summary>
        Falling
    }

    /// <summary>A signal group mode from v1.1.0, replaced by combining <see cref="ISignal"/> values.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [Obsolete(LegacySignalApi.Signals, true)]
    public enum SignalGroupMode
    {
        /// <summary>Removed.</summary>
        All,

        /// <summary>Removed.</summary>
        Any,

        /// <summary>Removed.</summary>
        AtLeast,

        /// <summary>Removed.</summary>
        Percent
    }
}

namespace OoplesFinance.StockIndicators.Builder.Catalogs
{
    /// <summary>The v1.1.0 signal catalog, replaced by <see cref="ISignal"/> values.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [Obsolete(LegacySignalApi.Signals, true)]
    public sealed class SignalCatalog
    {
        private SignalCatalog()
        {
        }

        /// <summary>Removed.</summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        [Obsolete(LegacySignalApi.Signals, true)]
        public SignalRuleBuilder When(SeriesHandle handle) => throw LegacySignalApi.Removed(LegacySignalApi.Signals);

        /// <summary>Removed.</summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        [Obsolete(LegacySignalApi.Signals, true)]
        public SignalRuleBuilder When(IndicatorKey key) => throw LegacySignalApi.Removed(LegacySignalApi.Signals);

        /// <summary>Removed.</summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        [Obsolete(LegacySignalApi.Signals, true)]
        public ExtendedSignalRuleBuilder Signal(SeriesHandle handle) => throw LegacySignalApi.Removed(LegacySignalApi.Signals);

        /// <summary>Removed.</summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        [Obsolete(LegacySignalApi.Signals, true)]
        public SignalGroupRuleBuilder Group(params SignalCondition[] conditions) => throw LegacySignalApi.Removed(LegacySignalApi.Signals);
    }
}

namespace OoplesFinance.StockIndicators.Builder.Signals
{
    // The rest of the v1.1.0 rule types. Nothing can obtain one without calling a member above, so they keep their
    // names and nothing else.

    /// <summary>Removed with the v1.1.0 signal catalog.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [Obsolete(LegacySignalApi.Signals, true)]
    public readonly struct SignalCondition
    {
    }

    /// <summary>Removed with the v1.1.0 signal catalog.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [Obsolete(LegacySignalApi.Signals, true)]
    public sealed class SignalRule
    {
        private SignalRule()
        {
        }
    }

    /// <summary>Removed with the v1.1.0 signal catalog.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [Obsolete(LegacySignalApi.Signals, true)]
    public sealed class SignalGroupRule
    {
        private SignalGroupRule()
        {
        }
    }

    /// <summary>Removed with the v1.1.0 signal catalog.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [Obsolete(LegacySignalApi.Signals, true)]
    public readonly struct SignalRuleBuilder
    {
    }

    /// <summary>Removed with the v1.1.0 signal catalog.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [Obsolete(LegacySignalApi.Signals, true)]
    public readonly struct SignalEmissionBuilder
    {
    }

    /// <summary>Removed with the v1.1.0 signal catalog.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [Obsolete(LegacySignalApi.Signals, true)]
    public readonly struct SignalRangeEmissionBuilder
    {
    }

    /// <summary>Removed with the v1.1.0 signal catalog.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [Obsolete(LegacySignalApi.Signals, true)]
    public sealed class SignalRangeRule
    {
        private SignalRangeRule()
        {
        }
    }

    /// <summary>Removed with the v1.1.0 signal catalog.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [Obsolete(LegacySignalApi.Signals, true)]
    public readonly struct SignalGroupRuleBuilder
    {
    }

    /// <summary>Removed with the v1.1.0 signal catalog.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [Obsolete(LegacySignalApi.Signals, true)]
    public readonly struct SignalGroupAggregationBuilder
    {
    }

    /// <summary>Removed with the v1.1.0 signal catalog.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [Obsolete(LegacySignalApi.Signals, true)]
    public sealed class SignalGroupState
    {
        private SignalGroupState()
        {
        }
    }

    /// <summary>Removed with the v1.1.0 signal catalog.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [Obsolete(LegacySignalApi.Signals, true)]
    public sealed class CompoundSignalRule
    {
        private CompoundSignalRule()
        {
        }
    }

    /// <summary>Removed with the v1.1.0 signal catalog.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [Obsolete(LegacySignalApi.Signals, true)]
    public sealed class SignalConditionSpec
    {
        private SignalConditionSpec()
        {
        }
    }

    /// <summary>Removed with the v1.1.0 signal catalog.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [Obsolete(LegacySignalApi.Signals, true)]
    public enum CompoundOperator
    {
        /// <summary>Removed.</summary>
        And,

        /// <summary>Removed.</summary>
        Or
    }

    /// <summary>Removed with the v1.1.0 signal catalog.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [Obsolete(LegacySignalApi.Signals, true)]
    public sealed class CompoundSignalBuilder
    {
        private CompoundSignalBuilder()
        {
        }
    }

    /// <summary>Removed with the v1.1.0 signal catalog.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [Obsolete(LegacySignalApi.Signals, true)]
    public sealed class CompoundConditionBuilder
    {
        private CompoundConditionBuilder()
        {
        }
    }

    /// <summary>Removed with the v1.1.0 signal catalog.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [Obsolete(LegacySignalApi.Signals, true)]
    public readonly struct ExtendedSignalRuleBuilder
    {
    }
}

namespace OoplesFinance.StockIndicators.Builder.Backtest
{
    /// <summary>The v1.1.0 backtest engine, replaced by a backtest configured on the run.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [Obsolete(LegacySignalApi.Backtest, true)]
    public sealed class BacktestEngine
    {
        /// <summary>Removed.</summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        [Obsolete(LegacySignalApi.Backtest, true)]
        public BacktestEngine(
            IndicatorRuntime runtime,
            StockData data,
            BacktestOptions? options = null,
            PositionSizingOptions? positionSizing = null,
            RiskManagementOptions? riskManagement = null) =>
            throw LegacySignalApi.Removed(LegacySignalApi.Backtest);

        /// <summary>Removed.</summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        [Obsolete(LegacySignalApi.Backtest, true)]
        public BacktestResults Run() => throw LegacySignalApi.Removed(LegacySignalApi.Backtest);
    }
}
