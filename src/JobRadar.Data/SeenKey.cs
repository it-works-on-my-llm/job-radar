using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace JobRadar.Data;

/// <summary>The key a posting is remembered by, even after its row is gone.</summary>
public static class SeenKey
{
    /// <summary>The first 8 bytes of SHA-256 over UTF-8 "definition_id|board_key|source_job_id", little-endian.</summary>
    public static long Compute(string definitionId, string boardKey, string sourceJobId)
    {
        ArgumentNullException.ThrowIfNull(definitionId);
        ArgumentNullException.ThrowIfNull(boardKey);
        ArgumentNullException.ThrowIfNull(sourceJobId);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{definitionId}|{boardKey}|{sourceJobId}"));
        return BinaryPrimitives.ReadInt64LittleEndian(hash);
    }
}
