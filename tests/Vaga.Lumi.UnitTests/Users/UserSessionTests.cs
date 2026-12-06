using Vaga.Lumi.Domain.Users;

namespace Vaga.Lumi.UnitTests.Users;

public sealed class UserSessionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Owner = Guid.CreateVersion7();

    private const string Key = "a-session-key";
    private const string Ticket = "a-protected-ticket";

    private static UserSession Start(
        DateTimeOffset? startedAt = null,
        DateTimeOffset? expiresAt = null) =>
        UserSession.Start(
            Key,
            Owner,
            Ticket,
            startedAt ?? Now,
            expiresAt ?? Now.AddHours(8));

    [Fact]
    public void Start_KeepsWhatItWasGiven()
    {
        var session = Start();

        Assert.Equal(Key, session.Id);
        Assert.Equal(Owner, session.UserId);
        Assert.Equal(Ticket, session.ProtectedTicket);
        Assert.Equal(Now, session.CreatedAt);
        Assert.Equal(Now, session.LastSeenAt);
        Assert.Equal(Now.AddHours(8), session.ExpiresAt);
    }

    /// <summary>
    /// A session with no owner could not be revoked by user and would survive account deletion,
    /// since the foreign key is what cascades.
    /// </summary>
    [Fact]
    public void Start_Rejects_AnEmptyOwner()
    {
        var exception = Assert.Throws<ArgumentException>(() =>
            UserSession.Start(Key, Guid.Empty, Ticket, Now, Now.AddHours(1)));

        Assert.Equal("userId", exception.ParamName);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Start_Rejects_AnEmptyKey(string key)
    {
        Assert.Throws<ArgumentException>(() =>
            UserSession.Start(key, Owner, Ticket, Now, Now.AddHours(1)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Start_Rejects_AnEmptyTicket(string ticket)
    {
        Assert.Throws<ArgumentException>(() =>
            UserSession.Start(Key, Owner, ticket, Now, Now.AddHours(1)));
    }

    [Fact]
    public void Start_Rejects_AKeyOverTheStorageLimit()
    {
        var tooLong = new string('k', UserSession.IdMaxLength + 1);

        var exception = Assert.Throws<ArgumentException>(() =>
            UserSession.Start(tooLong, Owner, Ticket, Now, Now.AddHours(1)));

        Assert.Equal("id", exception.ParamName);
    }

    [Fact]
    public void Start_Rejects_ATicketOverTheStorageLimit()
    {
        var tooLong = new string('t', UserSession.ProtectedTicketMaxLength + 1);

        var exception = Assert.Throws<ArgumentException>(() =>
            UserSession.Start(Key, Owner, tooLong, Now, Now.AddHours(1)));

        Assert.Equal("protectedTicket", exception.ParamName);
    }

    /// <summary>
    /// A session that is born expired is a bug somewhere upstream, and it would be read as a
    /// working session for however long it took something to check.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Start_Rejects_AnExpiryThatIsNotInTheFuture(int hours)
    {
        var exception = Assert.Throws<ArgumentException>(() =>
            UserSession.Start(Key, Owner, Ticket, Now, Now.AddHours(hours)));

        Assert.Equal("expiresAt", exception.ParamName);
    }

    [Fact]
    public void Renew_ReplacesTheTicket_AndSlidesTheExpiry()
    {
        var session = Start();
        var later = Now.AddHours(4);

        session.Renew("a-newer-ticket", later, later.AddHours(8));

        Assert.Equal("a-newer-ticket", session.ProtectedTicket);
        Assert.Equal(later, session.LastSeenAt);
        Assert.Equal(later.AddHours(8), session.ExpiresAt);
    }

    /// <summary>
    /// Renewing must not change who the session belongs to. A renewal arrives from the cookie
    /// middleware with a fresh ticket, and a ticket is where the identity lives.
    /// </summary>
    [Fact]
    public void Renew_DoesNotChange_TheOwnerOrTheKey()
    {
        var session = Start();

        session.Renew("a-newer-ticket", Now.AddHours(1), Now.AddHours(9));

        Assert.Equal(Owner, session.UserId);
        Assert.Equal(Key, session.Id);
        Assert.Equal(Now, session.CreatedAt);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Renew_Rejects_AnEmptyTicket(string ticket)
    {
        var session = Start();

        Assert.Throws<ArgumentException>(() =>
            session.Renew(ticket, Now.AddHours(1), Now.AddHours(9)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Renew_Rejects_AnExpiryThatIsNotInTheFuture(int hours)
    {
        var session = Start();
        var seenAt = Now.AddHours(1);

        Assert.Throws<ArgumentException>(() =>
            session.Renew("a-newer-ticket", seenAt, seenAt.AddHours(hours)));
    }

    /// <summary>
    /// Expiry is inclusive at the boundary: at the moment it expires, it has expired. The other
    /// reading leaves a one-tick window in which an expired session still authenticates.
    /// </summary>
    [Fact]
    public void HasExpiredAt_IsTrue_FromTheExpiryMomentOnward()
    {
        var session = Start(expiresAt: Now.AddHours(1));

        Assert.False(session.HasExpiredAt(Now));
        Assert.False(session.HasExpiredAt(Now.AddMinutes(59)));
        Assert.True(session.HasExpiredAt(Now.AddHours(1)));
        Assert.True(session.HasExpiredAt(Now.AddHours(2)));
    }

    [Fact]
    public void HasExpiredAt_Follows_ARenewal()
    {
        var session = Start(expiresAt: Now.AddHours(1));

        session.Renew(Ticket, Now.AddMinutes(30), Now.AddHours(5));

        Assert.False(session.HasExpiredAt(Now.AddHours(2)));
        Assert.True(session.HasExpiredAt(Now.AddHours(5)));
    }
}
