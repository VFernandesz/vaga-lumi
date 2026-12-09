using System.Text.Json.Serialization;

namespace Vaga.Lumi.Infrastructure.Rebase.Contracts;

/// <summary>
/// The serializer metadata for the Rebase payloads, generated at compile time.
/// </summary>
/// <remarks>
/// A source-generated context rather than reflection: the shape of what this client will accept is
/// then fixed at build time, so nothing decides at run time how to bind an unexpected document.
/// It also keeps the client working under trimming, which the chiselled container images invite.
/// </remarks>
[JsonSourceGenerationOptions(
    // Never: a case-insensitive match would quietly accept a renamed field under a different
    // casing, which is exactly the contract drift this client should notice rather than absorb.
    PropertyNameCaseInsensitive = false,
    // The provider sends nothing but the documented fields today. Reading an unexpected one as if
    // it were a known one is the risk worth avoiding, so unknown members are skipped silently and
    // deliberately: a page of jobs must not fail because the provider added a field.
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip)]
[JsonSerializable(typeof(JobListPayload))]
[JsonSerializable(typeof(FollowPayload))]
[JsonSerializable(typeof(ClosePayload))]
internal sealed partial class RebaseJsonContext : JsonSerializerContext;
