namespace Vaga.Lumi.Domain.Catalog;

// Each of these carries a Job prefix so that the natural property name is still free: a property
// named WorkMode of a type named WorkMode compiles, and then WorkMode.Remote inside the declaring
// type resolves to the property rather than the enum. That is a trap worth not setting.

/// <summary>
/// Whether the advertiser hires in Brazil.
/// </summary>
/// <remarks>
/// <see cref="Unknown"/> is a value the catalogue itself reports, not a parse failure standing in
/// for one. The distinction matters downstream: a job that may or may not hire in Brazil must never
/// be filtered out as if the answer were <see cref="No"/>.
/// </remarks>
public enum JobHiringInBrazil
{
    Unknown = 0,
    Yes = 1,
    No = 2,
}

/// <summary>
/// How the work is done, when the catalogue says.
/// </summary>
public enum JobWorkMode
{
    Remote = 1,
    Hybrid = 2,
    Onsite = 3,
}

/// <summary>
/// The seniority a job was tagged with.
/// </summary>
/// <remarks>
/// These live in the domain rather than beside the provider's contract because the scoring rules of
/// a later phase branch on them, and those rules are domain rules. The catalogue spells seniority
/// in Portuguese (<c>júnior</c>, <c>pleno</c>, <c>sênior</c>, <c>staff</c>, <c>liderança</c>); the
/// translation happens once, in the infrastructure layer, so nothing above it compares accented
/// string literals to decide a bonus.
/// </remarks>
public enum JobSeniority
{
    Junior = 1,
    Mid = 2,
    Senior = 3,
    Staff = 4,
    Leadership = 5,
}

/// <summary>
/// The contract on offer.
/// </summary>
public enum JobHiringModel
{
    /// <summary>Contractor, the usual arrangement for Brazilian developers.</summary>
    Pj = 1,

    /// <summary>Employer of record, used by foreign companies hiring in Brazil.</summary>
    Eor = 2,

    /// <summary>Employment under the Brazilian labour code.</summary>
    Clt = 3,
}
