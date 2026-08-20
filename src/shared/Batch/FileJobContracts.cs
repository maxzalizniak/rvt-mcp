using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Batch
{
    public sealed class FileJobDefinition
    {
        public int SchemaVersion { get; set; } = 1;
        public string JobId { get; set; }
        public string TargetVersion { get; set; }
        public string VersionPolicy { get; set; }
        public string OpenMode { get; set; } = "auto";
        public string SaveMode { get; set; } = "none";
        // Schema v1 jobs predate workshared support and must remain reject-on-read.
        public string WorksharedMode { get; set; } = "reject";
        public string WorksharedSaveMode { get; set; } = "replace_original_central";
        public string WorksetOpenMode { get; set; } = "open_all";
        public bool AllowVersionUpgrade { get; set; }
        public bool AuditOnOpen { get; set; }
        public string PreflightLevel { get; set; } = "standard";
        public string OutputDirectory { get; set; }
        public DateTime CreatedUtc { get; set; }
        public int InitialWorkerCount { get; set; } = 1;
        public int WorkerStartDelayMs { get; set; } = 10000;
        public int InactivityTimeoutSeconds { get; set; } = 60;
        public List<FileJobStep> Steps { get; set; } = new List<FileJobStep>();
    }

    public sealed class FileJobStep
    {
        public string Tool { get; set; }
        public JObject Params { get; set; } = new JObject();
    }

    public sealed class FileJobItem
    {
        public string ItemId { get; set; }
        public string Path { get; set; }
        public string OutputPath { get; set; }
        public string CommitId { get; set; }
        public string BackupPath { get; set; }
        public string ManifestPath { get; set; }
        public DateTime QueuedUtc { get; set; }
    }

    public sealed class FileJobControl
    {
        public int DesiredWorkers { get; set; } = 1;
        public bool CancelRequested { get; set; }
        public bool ForceCancel { get; set; }
        public DateTime UpdatedUtc { get; set; }
    }

    public sealed class FileJobItemResult
    {
        public string ItemId { get; set; }
        public string Path { get; set; }
        public string OutputPath { get; set; }
        public string State { get; set; }
        public string Reason { get; set; }
        public string Error { get; set; }
        public string WorkerId { get; set; }
        public int WorkerPid { get; set; }
        public string SourceVersion { get; set; }
        public string ResultVersion { get; set; }
        public bool UpgradeRequired { get; set; }
        public string VersionPolicy { get; set; }
        public long ResultSize { get; set; }
        public DateTime? ResultWriteTimeUtc { get; set; }
        public string BackupCreated { get; set; }
        public string LifecyclePhase { get; set; }
        public string CommitId { get; set; }
        public string ManifestPath { get; set; }
        public string SourceHash { get; set; }
        public string ResultHash { get; set; }
        public DateTime StartedUtc { get; set; }
        public DateTime FinishedUtc { get; set; }
        public JArray Steps { get; set; } = new JArray();
        public JArray Dialogs { get; set; } = new JArray();
        [Newtonsoft.Json.JsonProperty("stages")]
        public List<FileJobStageResult> Stages { get; set; } = new List<FileJobStageResult>();
    }

    public sealed class FileJobStageResult
    {
        [Newtonsoft.Json.JsonProperty("name")]
        public string Name { get; set; }
        [Newtonsoft.Json.JsonProperty("state")]
        public string State { get; set; }
        [Newtonsoft.Json.JsonProperty("started_at")]
        public DateTime? StartedAt { get; set; }
        [Newtonsoft.Json.JsonProperty("finished_at")]
        public DateTime? FinishedAt { get; set; }
        [Newtonsoft.Json.JsonProperty("duration_ms")]
        public long DurationMs { get; set; }
        [Newtonsoft.Json.JsonProperty("error_code")]
        public string ErrorCode { get; set; }
        [Newtonsoft.Json.JsonProperty("details")]
        public JObject Details { get; set; }
    }

    public sealed class WorksharedCommitManifest
    {
        public string JobId { get; set; }
        public string ItemId { get; set; }
        public string CommitId { get; set; }
        public string Phase { get; set; }
        public string SourcePath { get; set; }
        public string SourceWorksharingKind { get; set; }
        public string SourceCentralPath { get; set; }
        public string BackupPath { get; set; }
        public string SourceHash { get; set; }
        public string ResultHash { get; set; }
        public string BackupHash { get; set; }
        public DateTime UpdatedUtc { get; set; }
        public string Error { get; set; }
    }
}
