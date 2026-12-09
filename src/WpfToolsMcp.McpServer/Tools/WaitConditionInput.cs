using System.Text.Json.Serialization;
using WpfToolsMcp.Contracts;

namespace WpfToolsMcp.McpServer.Tools;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(AttachedWaitConditionInput), nameof(WaitConditionKind.Attached))]
[JsonDerivedType(typeof(VisibleWaitConditionInput), nameof(WaitConditionKind.Visible))]
[JsonDerivedType(typeof(EnabledWaitConditionInput), nameof(WaitConditionKind.Enabled))]
[JsonDerivedType(typeof(ActionableWaitConditionInput), nameof(WaitConditionKind.Actionable))]
[JsonDerivedType(typeof(BoundsStableWaitConditionInput), nameof(WaitConditionKind.BoundsStable))]
[JsonDerivedType(typeof(NumericValueEqualsWaitConditionInput), nameof(WaitConditionKind.NumericValueEquals))]
[JsonDerivedType(typeof(NameContainsWaitConditionInput), nameof(WaitConditionKind.NameContains))]
[JsonDerivedType(typeof(DependencyPropertyValueWaitConditionInput), nameof(WaitConditionKind.DependencyPropertyValue))]
[JsonDerivedType(typeof(DataContextValueWaitConditionInput), nameof(WaitConditionKind.DataContextValue))]
[JsonDerivedType(typeof(WindowOpenWaitConditionInput), nameof(WaitConditionKind.WindowOpen))]
[JsonDerivedType(typeof(WindowClosedWaitConditionInput), nameof(WaitConditionKind.WindowClosed))]
[JsonDerivedType(typeof(HiddenWaitConditionInput), nameof(WaitConditionKind.Hidden))]
public abstract record WaitConditionInput
{
    internal virtual long? WindowHandle => null;
    internal virtual IReadOnlyList<long> ExternalWindowHandles => Array.Empty<long>();

    internal abstract WaitCondition ToContract();
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AttachedWaitConditionInput : WaitConditionInput
{
    internal override WaitCondition ToContract() => new(WaitConditionKind.Attached);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record VisibleWaitConditionInput : WaitConditionInput
{
    internal override WaitCondition ToContract() => new(WaitConditionKind.Visible);
}

/// <summary>No element that matches is visible, for example after a progress indicator closed.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record HiddenWaitConditionInput : WaitConditionInput
{
    internal override WaitCondition ToContract() => new(WaitConditionKind.Hidden);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EnabledWaitConditionInput : WaitConditionInput
{
    internal override WaitCondition ToContract() => new(WaitConditionKind.Enabled);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ActionableWaitConditionInput : WaitConditionInput
{
    internal override WaitCondition ToContract() => new(WaitConditionKind.Actionable);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BoundsStableWaitConditionInput(
    int? HoldForMs = null) : WaitConditionInput
{
    internal override WaitCondition ToContract() =>
        new(WaitConditionKind.BoundsStable, HoldForMs: HoldForMs);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NumericValueEqualsWaitConditionInput(
    WaitScalar Expected,
    WaitComparison? Comparison = null) : WaitConditionInput
{
    internal override WaitCondition ToContract() =>
        new(WaitConditionKind.NumericValueEquals, Comparison: Comparison, Expected: Expected);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NameContainsWaitConditionInput(
    WaitScalar Expected,
    WaitComparison? Comparison = null) : WaitConditionInput
{
    internal override WaitCondition ToContract() =>
        new(WaitConditionKind.NameContains, Comparison: Comparison, Expected: Expected);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DependencyPropertyValueWaitConditionInput(
    string PropertyName,
    WaitScalar Expected,
    WaitComparison? Comparison = null,
    int? HoldForMs = null) : WaitConditionInput
{
    internal override WaitCondition ToContract() =>
        new(
            WaitConditionKind.DependencyPropertyValue,
            PropertyName: PropertyName,
            Comparison: Comparison,
            Expected: Expected,
            HoldForMs: HoldForMs);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DataContextValueWaitConditionInput(
    string DataContextPath,
    WaitScalar Expected,
    WaitComparison? Comparison = null,
    int? HoldForMs = null) : WaitConditionInput
{
    internal override WaitCondition ToContract() =>
        new(
            WaitConditionKind.DataContextValue,
            DataContextPath: DataContextPath,
            Comparison: Comparison,
            Expected: Expected,
            HoldForMs: HoldForMs);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WindowOpenWaitConditionInput(
    WaitWindowSelector Window) : WaitConditionInput
{
    internal override long? WindowHandle => Window.Handle;
    internal override IReadOnlyList<long> ExternalWindowHandles =>
        WaitWindowSelectorHandles.GetExternalWindowHandles(Window);

    internal override WaitCondition ToContract() =>
        new(WaitConditionKind.WindowOpen, Window: Window);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WindowClosedWaitConditionInput(
    WaitWindowSelector Window) : WaitConditionInput
{
    internal override long? WindowHandle => Window.Handle;
    internal override IReadOnlyList<long> ExternalWindowHandles =>
        WaitWindowSelectorHandles.GetExternalWindowHandles(Window);

    internal override WaitCondition ToContract() =>
        new(WaitConditionKind.WindowClosed, Window: Window);
}

file static class WaitWindowSelectorHandles
{
    internal static IReadOnlyList<long> GetExternalWindowHandles(WaitWindowSelector window) =>
        new long?[] { window.Handle, window.OwnerHandle }
            .Where(handle => handle.HasValue)
            .Select(handle => handle.GetValueOrDefault())
            .Distinct()
            .ToArray();
}
