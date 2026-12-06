using Vaga.Lumi.Domain.Auditing;

namespace Vaga.Lumi.UnitTests.Auditing;

public sealed class AuditLogTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Record_Keeps_WhatItWasGiven()
    {
        var user = Guid.CreateVersion7();

        var entry = AuditLog.Record(user, AuditAction.RebaseTokenSaved, "Rebase", "203.0.113.7", At);

        Assert.NotEqual(Guid.Empty, entry.Id);
        Assert.Equal(user, entry.UserId);
        Assert.Equal(AuditAction.RebaseTokenSaved, entry.Action);
        Assert.Equal("Rebase", entry.TargetId);
        Assert.Equal("203.0.113.7", entry.IpAddress);
        Assert.Equal(At, entry.At);
    }

    [Fact]
    public void Record_Refuses_AnEntryWithNoOwner()
    {
        var error = Assert.Throws<ArgumentException>(() =>
            AuditLog.Record(Guid.Empty, AuditAction.RebaseTokenSaved, null, null, At));

        Assert.Equal("userId", error.ParamName);
    }

    /// <summary>
    /// A value outside the enum would be stored as a number nothing can interpret, which is a trail
    /// entry that says an unknown thing happened.
    /// </summary>
    [Fact]
    public void Record_Refuses_AnActionThatIsNotOne()
    {
        var error = Assert.Throws<ArgumentOutOfRangeException>(() =>
            AuditLog.Record(Guid.CreateVersion7(), (AuditAction)999, null, null, At));

        Assert.Equal("action", error.ParamName);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Record_Treats_AnAbsentAddressAsNull(string? address)
    {
        var entry = AuditLog.Record(
            Guid.CreateVersion7(),
            AuditAction.RebaseTokenRemoved,
            null,
            address,
            At);

        Assert.Null(entry.IpAddress);
        Assert.Null(entry.TargetId);
    }

    [Fact]
    public void Record_Trims_WhatItStores()
    {
        var entry = AuditLog.Record(
            Guid.CreateVersion7(),
            AuditAction.RebaseTokenSaved,
            "  Rebase  ",
            "  203.0.113.7  ",
            At);

        Assert.Equal("Rebase", entry.TargetId);
        Assert.Equal("203.0.113.7", entry.IpAddress);
    }

    /// <summary>
    /// The address arrives from a request, so its length is not ours to trust. Truncating rather
    /// than throwing is the deliberate choice: losing the record of a token change because the
    /// address was odd would protect the incidental part and discard the important one.
    /// </summary>
    [Fact]
    public void Record_Truncates_RatherThanRefusing_AnOverlongAddress()
    {
        var entry = AuditLog.Record(
            Guid.CreateVersion7(),
            AuditAction.RebaseTokenSaved,
            new string('t', AuditLog.TargetIdMaxLength + 50),
            new string('a', AuditLog.IpAddressMaxLength + 50),
            At);

        Assert.Equal(AuditLog.IpAddressMaxLength, entry.IpAddress!.Length);
        Assert.Equal(AuditLog.TargetIdMaxLength, entry.TargetId!.Length);
    }

    /// <summary>
    /// Two entries recorded in the same instant still sort in the order they happened. The id is a
    /// version 7 GUID, which carries its own timestamp, so a trail read by id does not depend on a
    /// clock with millisecond resolution.
    /// </summary>
    [Fact]
    public void Record_Gives_EachEntryItsOwnIdentity()
    {
        var user = Guid.CreateVersion7();

        var first = AuditLog.Record(user, AuditAction.RebaseTokenSaved, null, null, At);
        var second = AuditLog.Record(user, AuditAction.RebaseTokenRemoved, null, null, At);

        Assert.NotEqual(first.Id, second.Id);
    }

    /// <summary>
    /// The trail is append-only by construction. This is a shape test, not a behaviour one: it
    /// fails the day somebody adds a setter or a mutating method, which is the day the trail stops
    /// being evidence.
    /// </summary>
    [Fact]
    public void AnEntry_Cannot_BeChangedAfterItIsRecorded()
    {
        var mutators = typeof(AuditLog)
            .GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Where(method => !method.IsSpecialName && method.DeclaringType == typeof(AuditLog))
            .Select(method => method.Name)
            .ToList();

        Assert.Empty(mutators);

        var writableProperties = typeof(AuditLog)
            .GetProperties()
            .Where(property => property.SetMethod?.IsPublic == true)
            .Select(property => property.Name)
            .ToList();

        Assert.Empty(writableProperties);
    }
}
