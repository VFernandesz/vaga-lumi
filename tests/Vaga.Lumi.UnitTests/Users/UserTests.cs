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
    /// Version 7 GUIDs are time ordered, which keeps inserts at the end of the primary key index
    /// instead of scattering them through it.
    /// </summary>
    [Fact]
    public void Register_AssignsATimeOrderedId()
    {
        var earlier = User.Register("a@example.com", "gh-1", CreatedAt);
        var later = User.Register("b@example.com", "gh-2", CreatedAt);

        Assert.NotEqual(Guid.Empty, earlier.Id);
        Assert.Equal(7, earlier.Id.Version);
        Assert.True(earlier.Id.CompareTo(later.Id) < 0, "Version 7 ids should sort by creation time.");
    }

    [Fact]
    public void Register_KeepsTheCreatedAtItWasGiven()
    {
        var user = User.Register("person@example.com", "gh-1", CreatedAt);

        Assert.Equal(CreatedAt, user.CreatedAt);
    }
}
