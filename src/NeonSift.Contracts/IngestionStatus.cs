using System.Text.Json.Serialization;

namespace NeonSift.Contracts;

/// <summary>
/// What the ingestion pipeline is doing. A C# 15 closed hierarchy, so a <c>switch</c> over it
/// is checked for exhaustiveness; the explicit discriminators keep the wire format
/// independent of C# type names: <c>{"kind":"scanning","volumeLabel":"Photos",...}</c>.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(Idle), "idle")]
[JsonDerivedType(typeof(Scanning), "scanning")]
[JsonDerivedType(typeof(Processing), "processing")]
[JsonDerivedType(typeof(Paused), "paused")]
[JsonDerivedType(typeof(Faulted), "faulted")]
public closed record IngestionStatus;

/// <summary>Nothing is running.</summary>
/// <param name="Assets">Photos in the catalog, including ones on offline volumes.</param>
/// <param name="Browsable">Photos with a thumbnail.</param>
/// <param name="Searchable">Photos with an embedding.</param>
/// <param name="Changes">
/// How many scans since the engine started found something changed: a file added, changed, gone,
/// back or renamed. A list of photos on screen is out of date when this moves, even when no count does.
/// </param>
public sealed record Idle(long Assets, long Browsable, long Searchable, long Changes = 0) : IngestionStatus;

/// <summary>Walking watched folders. Processing of files already found runs at the same time.</summary>
/// <param name="VolumeLabel">The volume being walked.</param>
/// <param name="FilesDiscovered">Supported files seen so far in this run.</param>
public sealed record Scanning(string VolumeLabel, int FilesDiscovered) : IngestionStatus;

/// <summary>The walk is finished and the remaining files are going through the pipeline.</summary>
/// <param name="Hashed">Files hashed in this run.</param>
/// <param name="Thumbnailed">Files given a thumbnail in this run.</param>
/// <param name="Embedded">Files embedded in this run.</param>
/// <param name="Remaining">Files this run still has to process.</param>
/// <param name="AssetsPerSecond">Average rate over this run.</param>
/// <param name="Backend">The inference backend in use, or "none".</param>
/// <param name="EmbeddingHeldBack">
/// Why photos are being made searchable more slowly than the machine could, or not at all
/// for now: "on battery", "heat" or "battery saver". Null at full pace. Scanning and
/// thumbnails are never held back.
/// </param>
public sealed record Processing(
    int Hashed, int Thumbnailed, int Embedded, int Remaining, double AssetsPerSecond, string Backend,
    string? EmbeddingHeldBack = null) : IngestionStatus;

/// <summary>Work is waiting.</summary>
/// <param name="Reason">For example "battery saver" or "heat".</param>
public sealed record Paused(string Reason) : IngestionStatus;

/// <summary>The last run stopped on an error that was not about a single file.</summary>
/// <param name="Stage">Where it happened.</param>
/// <param name="Reason">What happened.</param>
public sealed record Faulted(string Stage, string Reason) : IngestionStatus;
