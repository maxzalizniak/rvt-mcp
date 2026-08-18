using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Batch
{
    public sealed class FileJobDefinition
    {
        public string JobId { get; set; }
        public string TargetVersion { get; set; }
        public string OpenMode { get; set; } = "auto";
        public string SaveMode { get; set; } = "none";
        public bool AuditOnOpen { get; set; }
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
        public long ResultSize { get; set; }
        public DateTime? ResultWriteTimeUtc { get; set; }
        public string BackupCreated { get; set; }
        public DateTime StartedUtc { get; set; }
        public DateTime FinishedUtc { get; set; }
        public JArray Steps { get; set; } = new JArray();
        public JArray Dialogs { get; set; } = new JArray();
    }
}
