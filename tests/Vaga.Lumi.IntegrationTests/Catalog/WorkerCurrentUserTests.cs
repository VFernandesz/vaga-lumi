using Vaga.Lumi.Infrastructure.Persistence;

namespace Vaga.Lumi.IntegrationTests.Catalog;

/// <summary>
/// The identity a background scope declares for itself.
/// </summary>
/// <remarks>
/// No database here — the point of these is the rule that keeps one scope from standing for two
/// users, which is where a background job would start reading rows that belong to somebody else.
/// </remarks>
public sealed class WorkerCurrentUserTests
{
    /// <summary>
    /// Unset until declared, so a scope nobody claimed reads no personal data at all rather than
    /// falling back to some default user.
    /// </summary>
    [Fact]
    public void Identity_Starts_Unset() => Assert.Null(new WorkerCurrentUser().Id);

    [Fact]
    public void Identity_Is_WhateverTheScopeDeclared()
    {
        var user = Guid.NewGuid();
        var current = new WorkerCurrentUser();

        current.Become(user);

        Assert.Equal(user, current.Id);
    }

    /// <summary>
    /// The rule worth enforcing. The context in a scope has already resolved its query filter and
    /// may be tracking one user's rows, so a scope that changed hands would answer a second user's
    /// questions with the first one's data. There is no reason to do it, so it is refused.
    /// </summary>
    [Fact]
    public void Identity_Cannot_ChangeHands()
    {
        var current = new WorkerCurrentUser();

        current.Become(Guid.NewGuid());

        Assert.Throws<InvalidOperationException>(() => current.Become(Guid.NewGuid()));
    }

    /// <summary>
    /// Not even to the same user twice: a second call means the caller lost track of whether the
    /// scope was fresh, and that is the state the rule above exists to catch.
    /// </summary>
    [Fact]
    public void Identity_Cannot_BeDeclaredTwice_EvenForTheSameUser()
    {
        var user = Guid.NewGuid();
        var current = new WorkerCurrentUser();

        current.Become(user);

        Assert.Throws<InvalidOperationException>(() => current.Become(user));
    }

    /// <summary>
    /// The empty Guid is not a user. Accepting it would make the filter match rows nobody owns and
    /// read as "declared" to every check that only asks whether an identity is set.
    /// </summary>
    [Fact]
    public void Identity_Refuses_TheEmptyUser() =>
        Assert.Throws<ArgumentException>(() => new WorkerCurrentUser().Become(Guid.Empty));
}
