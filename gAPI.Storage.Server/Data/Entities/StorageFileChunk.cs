namespace gAPI.Storage.Server.Data.Entities;

public class StorageFileChunk
{
    public long StorageFileId { get; set; }
    public long Sequence { get; set; }
    public byte[] Data { get; set; } = [];
}
