using System.Text.Json.Serialization;

namespace Rag.Core;

// Common contracts for connectors that copy content from external systems into a dedicated document library.
// Configurations never hold secret values: credentials are referenced by environment variable name and are
// resolved in memory by the host process at run time.

[JsonConverter(typeof(JsonStringEnumConverter<ExternalConnectorKind>))]
public enum ExternalConnectorKind { ConfluenceCloud, Sitemap }

/// <summary>What happens to a copy whose item disappears from the origin. Keep is the default: nothing is deleted.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ExternalConnectorDeletionPolicy>))]
public enum ExternalConnectorDeletionPolicy { Keep, Retire }

[JsonConverter(typeof(JsonStringEnumConverter<ExternalItemState>))]
public enum ExternalItemState { Active, DeletedAtOrigin, Excluded, Retired }

[JsonConverter(typeof(JsonStringEnumConverter<ExternalRunKind>))]
public enum ExternalRunKind { Test, Discover, Sync }

[JsonConverter(typeof(JsonStringEnumConverter<ExternalRunStatus>))]
public enum ExternalRunStatus { Running, Succeeded, Partial, Failed, Cancelled }

public sealed record ExternalConnectorSettings(
    string? SiteUrl = null, string? SpaceKey = null,
    string? SitemapUrl = null, List<string>? PathPrefixes = null,
    int MaxDocuments = 8, int PageSize = 25, int MinDelayMilliseconds = 500);

public sealed record ExternalConnectorCredentialRefs(string? EmailVariable = null, string? TokenVariable = null);

public sealed record ExternalConnectorConfigChange(long Revision, DateTimeOffset AtUtc, string Summary);

public sealed record ExternalConnectorSource(string Id, ExternalConnectorKind Kind, string Title, bool Enabled,
    ExternalConnectorSettings Settings, ExternalConnectorCredentialRefs Credentials,
    ExternalConnectorDeletionPolicy DeletionPolicy, string LibraryId, long Revision,
    DateTimeOffset CreatedUtc, DateTimeOffset UpdatedUtc, List<ExternalConnectorConfigChange> History);

/// <summary>Input to create (Kind required) or edit (ExpectedRevision required) a source.</summary>
public sealed record ExternalConnectorInput(string? Id = null, string? Title = null, ExternalConnectorKind? Kind = null,
    ExternalConnectorSettings? Settings = null, ExternalConnectorCredentialRefs? Credentials = null,
    ExternalConnectorDeletionPolicy? DeletionPolicy = null, long? ExpectedRevision = null);

/// <summary>Ledger entry for one origin item and its copy in the connector mirror.</summary>
public sealed record ExternalConnectorItem(string ExternalId, string Title, string? OriginUrl, string? Version,
    string? ETag, string? LastModified, string? ContentSha256, string FileName, ExternalItemState State, string? Reason,
    DateTimeOffset FirstSeenUtc, DateTimeOffset UpdatedUtc, string LastRunId, bool RetiredByUser = false);

public sealed record ExternalConnectorCheck(string Id, string Label, bool Passed, string Detail);
public sealed record ExternalConnectorContainer(string Id, string Name, string? Detail);
public sealed record ExternalRunCounters(int Seen = 0, int Added = 0, int Updated = 0, int Unchanged = 0,
    int DeletedAtOrigin = 0, int Retired = 0, int Excluded = 0, int Errors = 0);
public sealed record ExternalRunEvent(string Level, string? ExternalId, string? OriginUrl, string Message);

public sealed record ExternalConnectorRun(string Id, string SourceId, ExternalRunKind Kind, bool Full,
    ExternalRunStatus Status, DateTimeOffset StartedUtc, DateTimeOffset? FinishedUtc, string Phase, int Requests,
    ExternalRunCounters Counters, List<ExternalRunEvent> Events, List<ExternalConnectorCheck>? Checks,
    List<ExternalConnectorContainer>? Containers, string? Error, string? PublicationBefore, string? PublicationAfter,
    long SourceRevision);

/// <summary>Source view for the UI: no secret values, only whether each referenced variable is defined.</summary>
public sealed record ExternalConnectorSourceView(ExternalConnectorSource Source, bool CredentialsAvailable,
    List<string> MissingVariables, int ActiveDocuments, int DeletedAtOrigin, int Excluded, int Retired,
    ExternalConnectorRun? LastRun, ExternalConnectorRun? ActiveRun, DocumentLibraryStatus? Library, bool PendingPublication,
    string MirrorRoot);

public sealed record ExternalConnectorDocumentView(ExternalConnectorItem Item, string? ResourceId, bool? Published,
    bool? Allowed);

// Connector-side contracts.

public sealed record ExternalConnectorKnownItem(string ExternalId, string? Version, string? ETag, string? LastModified,
    string? ContentSha256, ExternalItemState State);

/// <summary>A readable item. Markdown is null when the origin confirmed it is unchanged (no download was needed).</summary>
public sealed record ExternalConnectorDocument(string ExternalId, string Title, string OriginUrl, string Version,
    DateTimeOffset? ModifiedUtc, byte[]? Markdown, string? ETag = null, string? LastModified = null, bool Simplified = false);

public sealed record ExternalConnectorExclusion(string ExternalId, string Title, string? OriginUrl, string Reason);
public sealed record ExternalConnectorItemError(string ExternalId, string? OriginUrl, string Message);

/// <summary>
/// Result of reading the origin. CompleteEnumeration means every in-scope item was listed, so an item absent from
/// Documents, Excluded and Errors no longer exists at the origin. Errors keep the previous copy untouched.
/// </summary>
public sealed record ExternalConnectorCollection(List<ExternalConnectorDocument> Documents,
    List<ExternalConnectorExclusion> Excluded, List<ExternalConnectorItemError> Errors, bool CompleteEnumeration, int Requests);

public interface IExternalSourceConnector : IDisposable
{
    Task<List<ExternalConnectorCheck>> TestAsync(CancellationToken cancellation);
    Task<List<ExternalConnectorContainer>> DiscoverAsync(CancellationToken cancellation);
    Task<ExternalConnectorCollection> CollectAsync(IReadOnlyDictionary<string, ExternalConnectorKnownItem> known, bool full,
        Action<string> progress, CancellationToken cancellation);
    int Requests { get; }
}

/// <summary>HTTP failure with its status, so tests and checks can tell authentication, permission and availability apart.</summary>
public sealed class ExternalConnectorHttpException(int status, string message) : InvalidOperationException(message)
{
    public int Status { get; } = status;
}
