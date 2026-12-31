namespace RvtIO.Parsing;

internal static partial class TfBlockDeserializer
{
    internal sealed record RoomColorEntry(string Name, uint Color, int PatternId);

    private static List<RoomColorEntry> ReadRoomColorEntries(Cursor cursor)
    {
        uint count = ReadU32(cursor);
        var colors = new List<RoomColorEntry>();
        if (count == uint.MaxValue) return colors;
        if (count > 10_000) throw Fail;
        for (uint i = 0; i < count; i++)
        {
            string name = "";
            int storage = 0, pattern = 0;
            uint color = 0;
            byte byRange = 1, hidden = 1, placeholder = 1;
            // The fields follow the order of the file's own class; the booleans that are not used are read and dropped.
            foreach (var field in SerializationFields(687) ?? throw Fail)
                switch (field.Name)
                {
                    case "m_caption": ReadString(cursor); break; // Caption is independent of the value used to select a room.
                    case "m_paramStorage":
                        name = ReadString(cursor);
                        ReadF64(cursor);
                        ReadElementId(cursor); // ElementId and integer storage slots.
                        ReadI32(cursor);
                        storage = ReadI32(cursor);
                        break;
                    case "m_color": color = ReadU32(cursor); break;
                    case "m_fillPatternId": pattern = ReadElementId(cursor); break;
                    case "m_bByRange": byRange = ReadRoomColorByte(cursor); break;
                    case "m_bHidden": hidden = ReadRoomColorByte(cursor); break;
                    case "m_isPlaceholder": placeholder = ReadRoomColorByte(cursor); break;
                    case "m_bColorManually" or "m_bDefaultCaption" or "m_bInUse" or "~m_bIsLowest": ReadRoomColorByte(cursor); break;
                    default: throw Fail;
                }
            if (storage == 3 && name.Length > 0 && color <= 0xFFFFFF
                && byRange == 0 && hidden == 0 && placeholder == 0)
                colors.Add(new RoomColorEntry(name, color, pattern));
        }
        return colors;
    }

    private static byte ReadRoomColorByte(Cursor cursor)
    {
        if (!cursor.Take(1)) throw Fail;
        return cursor.D[cursor.Pos - 1];
    }
}
