namespace AfterAction.Core.Ingest;

/// <summary>A stored section together with its embedding vector.</summary>
public sealed record EmbeddedSection(SectionChunk Section, float[] Vector);

/// <summary>An embedding to persist for one section row.</summary>
public sealed record SectionEmbedding(int SectionId, string Provider, string Model, float[] Vector);