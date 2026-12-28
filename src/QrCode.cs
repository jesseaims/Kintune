using System.Text;

namespace Kintune;

/// <summary>
/// Un QR della sola misura che serve qui: versione 4, correzione M, fino a 62 byte. Basta al Client ID per l'iPhone e non lo fa uscire dal PC.
/// </summary>
internal static class QrCode
{
    public const int Size = 33;
    private const int DataPerBlock = 32, CheckPerBlock = 18;

    /// <summary>I quadretti scuri, come [riga, colonna].</summary>
    public static bool[,] Encode(string text)
    {
        byte[] payload = Encoding.UTF8.GetBytes(text);
        if (payload.Length > 62) throw new ArgumentException("Testo troppo lungo per questo QR.", nameof(text));

        // Modo byte, lunghezza, contenuto, fine; poi il riempimento previsto dallo standard.
        var bits = new List<bool>();
        void Append(int value, int count) { for (int i = count - 1; i >= 0; i--) bits.Add((value >> i & 1) == 1); }
        Append(4, 4);
        Append(payload.Length, 8);
        foreach (byte b in payload) Append(b, 8);
        Append(0, 4);
        for (int pad = 0xEC; bits.Count < DataPerBlock * 2 * 8; pad ^= 0xEC ^ 0x11) Append(pad, 8);
        byte[] data = bits.Chunk(8).Select(chunk => (byte)chunk.Aggregate(0, (value, bit) => value << 1 | (bit ? 1 : 0))).ToArray();

        // I due blocchi si alternano, prima i dati e poi la correzione.
        byte[][] blocks = [data[..DataPerBlock], data[DataPerBlock..]];
        byte[][] checks = [Check(blocks[0]), Check(blocks[1])];
        var words = Enumerable.Range(0, DataPerBlock).SelectMany(i => blocks.Select(block => block[i]))
            .Concat(Enumerable.Range(0, CheckPerBlock).SelectMany(i => checks.Select(check => check[i]))).ToArray();

        var dark = new bool[Size, Size];
        var taken = new bool[Size, Size];
        void Set(int row, int column, bool value) { dark[row, column] = value; taken[row, column] = true; }

        for (int i = 0; i < Size; i++)
        {
            Set(6, i, i % 2 == 0);
            Set(i, 6, i % 2 == 0);
        }
        foreach (var (row, column) in new[] { (3, 3), (3, Size - 4), (Size - 4, 3) })
            for (int y = -4; y <= 4; y++)
                for (int x = -4; x <= 4; x++)
                    if (row + y is >= 0 and < Size && column + x is >= 0 and < Size)
                        Set(row + y, column + x, Math.Max(Math.Abs(x), Math.Abs(y)) is not (2 or 4));
        for (int y = -2; y <= 2; y++)
            for (int x = -2; x <= 2; x++) Set(26 + y, 26 + x, Math.Max(Math.Abs(x), Math.Abs(y)) != 1);

        // Formato: correzione M, maschera 0. Scritto due volte.
        const int Format = 0b101010000010010;
        for (int i = 0; i < 15; i++)
        {
            bool bit = (Format >> i & 1) == 1;
            if (i < 8) Set(8, Size - 1 - i, bit);
            else Set(Size - 15 + i, 8, bit);
            if (i < 6) Set(i, 8, bit);
            else if (i < 8) Set(i + 1, 8, bit);
            else if (i == 8) Set(8, 7, bit);
            else Set(8, 14 - i, bit);
        }
        Set(Size - 8, 8, true);

        // I dati salgono e scendono a coppie di colonne, da destra.
        int index = 0;
        bool up = true;
        for (int right = Size - 1; right > 0; right -= 2, up = !up)
        {
            if (right == 6) right--;
            for (int i = 0; i < Size; i++)
                for (int column = right; column > right - 2; column--)
                {
                    int row = up ? Size - 1 - i : i;
                    if (taken[row, column]) continue;
                    bool bit = index < words.Length * 8 && (words[index / 8] >> (7 - index % 8) & 1) == 1;
                    dark[row, column] = bit ^ (row + column) % 2 == 0;
                    index++;
                }
        }
        return dark;
    }

    // Reed-Solomon su GF(256), polinomio 0x11D.
    private static byte[] Check(byte[] data)
    {
        var generator = new byte[CheckPerBlock];
        generator[^1] = 1;
        int root = 1;
        for (int i = 0; i < CheckPerBlock; i++)
        {
            for (int j = 0; j < CheckPerBlock; j++)
                generator[j] = (byte)(Multiply(generator[j], root) ^ (j + 1 < CheckPerBlock ? generator[j + 1] : 0));
            root = Multiply(root, 2);
        }
        var rest = new byte[CheckPerBlock];
        foreach (byte value in data)
        {
            int factor = value ^ rest[0];
            Array.Copy(rest, 1, rest, 0, CheckPerBlock - 1);
            rest[^1] = 0;
            for (int j = 0; j < CheckPerBlock; j++) rest[j] ^= (byte)Multiply(generator[j], factor);
        }
        return rest;
    }

    private static int Multiply(int a, int b)
    {
        int product = 0;
        for (; b > 0; b >>= 1, a = a << 1 ^ (a >> 7) * 0x11D)
            if ((b & 1) == 1) product ^= a;
        return product;
    }
}
