using System.Collections.Generic;
using Newtonsoft.Json;

namespace RvtMcp.FixtureGenerator
{
    internal sealed class GeneratorRequest
    {
        [JsonProperty("schema_version")]
        public int SchemaVersion { get; set; } = 1;
        [JsonProperty("request_id")]
        public string RequestId { get; set; }
        [JsonProperty("revit_year")]
        public int RevitYear { get; set; }
        [JsonProperty("output_directory")]
        public string OutputDirectory { get; set; }
        [JsonProperty("builder_version")]
        public string BuilderVersion { get; set; }
        [JsonProperty("recipe_paths")]
        public List<string> RecipePaths { get; set; } = new List<string>();
        [JsonProperty("result_path")]
        public string ResultPath { get; set; }
        [JsonProperty("log_path")]
        public string LogPath { get; set; }
    }
}
