namespace PictureMobver.Infrastructure.CharacterStudio;

/// <summary>Output locator returned by a ComfyUI history entry.</summary>
public sealed record ComfyUiOutputReference(string FileName, string Subfolder, string Type = "output");
