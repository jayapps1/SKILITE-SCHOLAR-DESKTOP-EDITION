using System.Buffers.Binary;

namespace SkiliteScholar.Domain.Retrieval;

/// <summary>
/// Compact IEEE-754 little-endian binary vector serialization (4 bytes per float) and
/// validated cosine similarity / reciprocal rank fusion math for local SQLite retrieval.
/// </summary>
public static class VectorMath
{
    public static byte[] SerializeFloat32(ReadOnlySpan<float> vector)
    {
        var bytes = new byte[vector.Length * sizeof(float)];
        for (var i = 0; i < vector.Length; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * sizeof(float), sizeof(float)), vector[i]);
        }

        return bytes;
    }

    public static float[] DeserializeFloat32(ReadOnlySpan<byte> bytes, int expectedDimensions)
    {
        if (expectedDimensions <= 0 || bytes.Length != expectedDimensions * sizeof(float))
        {
            throw new InvalidOperationException(
                $"Vector byte length ({bytes.Length}) does not match expected {expectedDimensions} float32 dimensions.");
        }

        var result = new float[expectedDimensions];
        for (var i = 0; i < expectedDimensions; i++)
        {
            result[i] = BinaryPrimitives.ReadSingleLittleEndian(bytes.Slice(i * sizeof(float), sizeof(float)));
        }

        return result;
    }

    /// <summary>
    /// Validates that a vector matches expected dimensions, contains only finite floats,
    /// and has a strictly positive L2 norm.
    /// </summary>
    public static bool TryValidateVector(ReadOnlySpan<float> vector, int expectedDimensions, out string? error)
    {
        if (expectedDimensions <= 0 || vector.Length != expectedDimensions)
        {
            error = $"Vector dimension mismatch: expected {expectedDimensions}, received {vector.Length}.";
            return false;
        }

        double normSq = 0;
        for (var i = 0; i < vector.Length; i++)
        {
            var v = vector[i];
            if (!float.IsFinite(v))
            {
                error = $"Vector contains non-finite value at index {i}.";
                return false;
            }

            normSq += (double)v * v;
        }

        if (normSq <= 0 || !double.IsFinite(normSq))
        {
            error = "Vector has zero or invalid norm and cannot be used for cosine similarity.";
            return false;
        }

        error = null;
        return true;
    }

    /// <summary>
    /// Computes cosine similarity = dot(A, B) / (norm(A) * norm(B)).
    /// Returns false when dimensions mismatch, values are non-finite, or either vector has zero norm.
    /// </summary>
    public static bool TryCosineSimilarity(ReadOnlySpan<float> a, ReadOnlySpan<float> b, out double similarity)
    {
        similarity = 0;
        if (a.Length == 0 || a.Length != b.Length)
        {
            return false;
        }

        double dot = 0;
        double normA = 0;
        double normB = 0;

        for (var i = 0; i < a.Length; i++)
        {
            var va = a[i];
            var vb = b[i];
            if (!float.IsFinite(va) || !float.IsFinite(vb))
            {
                return false;
            }

            dot += (double)va * vb;
            normA += (double)va * va;
            normB += (double)vb * vb;
        }

        if (normA <= 0 || normB <= 0)
        {
            return false;
        }

        var denom = Math.Sqrt(normA) * Math.Sqrt(normB);
        if (denom <= 0 || !double.IsFinite(denom))
        {
            return false;
        }

        similarity = Math.Clamp(dot / denom, -1.0, 1.0);
        return true;
    }

    /// <summary>
    /// Reciprocal Rank Fusion (RRF) combines rankings from distinct retrieval signals
    /// (semantic cosine rank + local keyword rank) without naively adding incompatible raw scores.
    /// </summary>
    public static double ReciprocalRankFusion(int? semanticRank1Based, int? keywordRank1Based, int k = 60)
    {
        double score = 0;
        if (semanticRank1Based is > 0) score += 1.0 / (k + semanticRank1Based.Value);
        if (keywordRank1Based is > 0) score += 1.0 / (k + keywordRank1Based.Value);
        return score;
    }
}
