using Vaga.Lumi.Domain.Users;

namespace Vaga.Lumi.UnitTests.Users;

public sealed class UserTests
{
    private static readonly DateTimeOffset CreatedAt = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("Person@Example.com", "person@example.com")]
    [InlineData("  person@example.com  ", "person@example.com")]
    [InlineData("PERSON@EXAMPLE.COM", "person@example.com")]
    public void Register_NormalisesTheEmail(string input, string expected)
    {
        var user = User.Register(input, "gh-1", CreatedAt);

        Assert.Equal(expected, user.Email);
    }

    /// <summary>
    /// The allow-list is compared against the stored e-mail, so two spellings of one address must
    /// not produce two rows that both look valid.
    /// </summary>
    [Fact]
    public void Register_TreatsCaseVariantsOfOneAddress_AsTheSameEmail()
    {
        var first = User.Register("person@example.com", "gh-1", CreatedAt);
        var second = User.Register("PERSON@example.COM", "gh-2", CreatedAt);

        Assert.Equal(first.Email, second.Email);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Register_Rejects_AnEmptyEmail(string email)
    {
        Assert.Throws<ArgumentException>(() => User.Register(email, "gh-1", CreatedAt));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Register_Rejects_AnEmptyExternalLoginId(string externalLoginId)
    {
        Assert.Throws<ArgumentException>(
            () => User.Register("person@example.com", externalLoginId, CreatedAt));
    }

    [Fact]
    public void Register_Rejects_AnEmailOverTheStorageLimit()
    {
        var local = new string('a', User.EmailMaxLength);
        var tooLong = $"{local}@example.com";

        var exception = Assert.Throws<ArgumentException>(
            () => User.Register(tooLong, "gh-1", CreatedAt));

        Assert.Equal("email", exception.ParamName);
    }

    /// <summary>
    /// The limit matches the column width, so a value that the entity accepts can always be stored.
    /// </summary>
    [Fact]
    public void Register_Accepts_AnEmailExactlyAtTheLimit()
    {
        var atLimit = new string('a', User.EmailMaxLength - "@example.com".Length) + "@example.com";

        var user = User.Register(atLimit, "gh-1", CreatedAt);

        Assert.Equal(User.EmailMaxLength, user.Email.Length);
    }

    [Fact]
    public void Register_Rejects_AnExternalLoginIdOverTheStorageLimit()
    {
        var tooLong = new string('x', User.ExternalLoginIdMaxLength + 1);

        var exception = Assert.Throws<ArgumentException>(
            () => User.Register("person@example.com", tooLong, CreatedAt));

        Assert.Equal("externalLoginId", exception.ParamName);
    }

    /// <summary>
    /// Version 7, not version 4. The id is time ordered, so inserts land at the end of the primary
    /// key index instead of scattering through it. This asserts the version and nothing more:
    /// swapping <c>Guid.CreateVersion7</c> for <c>Guid.NewGuid</c> would produce version 4 and fail
    /// here, which is the regression worth catching.
    /// </summary>
    /// <remarks>
    /// It deliberately does not assert that two ids sort in creation order. Version 7 timestamps
    /// have millisecond precision, so ids minted in the same millisecond differ only in random bits
    /// and their relative order is undefined — an earlier version of this test asserted it and
    /// failed roughly half the time. Separately, <see cref="Guid.CompareTo(Guid)"/> does not order
    /// by the big-endian byte sequence that PostgreSQL's <c>uuid</c> type sorts on, so that
    /// assertion would not have measured the property it claimed to even with a delay added.
    /// </remarks>
    [Fact]
    public void Register_AssignsAVersion7Id()
    {
        var user = User.Register("person@example.com", "gh-1", CreatedAt);

        Assert.NotEqual(Guid.Empty, user.Id);
        Assert.Equal(7, user.Id.Version);
    }

    [Fact]
    public void Register_AssignsADistinctIdPerUser()
    {
        var first = User.Register("a@example.com", "gh-1", CreatedAt);
        var second = User.Register("b@example.com", "gh-2", CreatedAt);

        Assert.NotEqual(first.Id, second.Id);
    }

    [Fact]
    public void Register_KeepsTheCreatedAtItWasGiven()
    {
        var user = User.Register("person@example.com", "gh-1", CreatedAt);

        Assert.Equal(CreatedAt, user.CreatedAt);
    }
}
