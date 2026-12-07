using System.Text.Json.Serialization;

namespace Wol.Engine.World;

/// <summary>Optional counters owned by the native field, updated in place on its source clock.</summary>
public sealed class FieldCpuTimings
{
    [JsonPropertyName("motion_bytes")] public long MotionBytes { get; internal set; }
    [JsonPropertyName("motion_usec")] public long MotionUsec { get; internal set; }
    [JsonPropertyName("rigs_bytes")] public long RigsBytes { get; internal set; }
    [JsonPropertyName("rigs_usec")] public long RigsUsec { get; internal set; }
    [JsonPropertyName("particles_bytes")] public long ParticlesBytes { get; internal set; }
    [JsonPropertyName("particles_usec")] public long ParticlesUsec { get; internal set; }
    [JsonPropertyName("characters_bytes")] public long CharactersBytes { get; internal set; }
    [JsonPropertyName("characters_usec")] public long CharactersUsec { get; internal set; }
    [JsonPropertyName("camera_bytes")] public long CameraBytes { get; internal set; }
    [JsonPropertyName("camera_usec")] public long CameraUsec { get; internal set; }
    [JsonPropertyName("jobs_bytes")] public long JobsBytes { get; internal set; }
    [JsonPropertyName("jobs_usec")] public long JobsUsec { get; internal set; }
    [JsonPropertyName("dialogue_bytes")] public long DialogueBytes { get; internal set; }
    [JsonPropertyName("dialogue_usec")] public long DialogueUsec { get; internal set; }
    [JsonPropertyName("allocated_bytes")] public long AllocatedBytes { get; internal set; }
    [JsonPropertyName("facing_queries")] public long FacingQueries { get; internal set; }
    [JsonPropertyName("ticks")] public long Ticks { get; internal set; }
}
