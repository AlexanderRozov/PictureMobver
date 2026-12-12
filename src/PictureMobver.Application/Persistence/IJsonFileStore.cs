namespace PictureMobver.Application.Persistence;

/// <summary>AOT-friendly JSON persistence port; concrete file handling belongs to Infrastructure.</summary>
public interface IJsonFileStore<T> where T : class
{
    public T? Load();
    public void Save(T value);
}
