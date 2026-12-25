namespace WorkflowBoard;

/// <summary>Reads the ICONDIR header so tests can verify a multi-size .ico.</summary>
public static class IcoFile
{
    public static bool TryReadSizes(byte[] data, out IReadOnlyList<int> sizes)
    {
        sizes = Array.Empty<int>();
        if (data is null || data.Length < 6) return false;
        if (data[0] != 0 || data[1] != 0 || data[2] != 1 || data[3] != 0) return false;

        var count = BitConverter.ToUInt16(data, 4);
        if (count == 0 || data.Length < 6 + (count * 16)) return false;

        var found = new List<int>(count);
        for (var i = 0; i < count; i++)
        {
            var offset = 6 + (i * 16);
            var width = data[offset] == 0 ? 256 : data[offset];
            var height = data[offset + 1] == 0 ? 256 : data[offset + 1];
            if (width != height) return false;
            found.Add(width);
        }

        sizes = found;
        return true;
    }
}
