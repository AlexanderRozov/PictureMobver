namespace PictureMobver.Infrastructure.CharacterStudio;

/// <summary>ComfyUI input-image reference returned by the upload endpoint.</summary>
public sealed record ComfyUiUploadedImage(string FileName, string Subfolder, string Type);
