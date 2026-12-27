namespace NeonSift.Engine.Ingestion;

/// <summary>
/// How far an asset has come through the pipeline. Stored in <c>Assets.PipelineState</c>;
/// the numbers are part of the schema and must not be reused.
/// </summary>
internal enum PipelineState
{
    /// <summary>Found on disk; size and modified time recorded.</summary>
    Discovered = 0,

    /// <summary>Content hash recorded.</summary>
    Hashed = 1,

    /// <summary>Metadata read and thumbnail cached: browsable. (Sprint 4.)</summary>
    Thumbnailed = 2,

    /// <summary>Embedding stored: searchable. (Sprint 6.)</summary>
    Embedded = 3,

    /// <summary>A stage could not process the file. <c>FailureReason</c> says which and why.</summary>
    Failed = 100,
}
