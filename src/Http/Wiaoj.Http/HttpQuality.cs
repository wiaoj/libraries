using Wiaoj.Primitives;

namespace Wiaoj.Http;

/// <summary>An exact HTTP weight in thousandths. Default is the valid exclusion weight zero.</summary>
public readonly record struct HttpQuality {
    private const int Scale = 1000;
    public int Thousandths { get; }
    public HttpQuality(int thousandths) {
        if(thousandths is < 0 or > Scale) throw new ArgumentOutOfRangeException(nameof(thousandths));
        Thousandths = thousandths;
    }
    public static HttpQuality Zero => default;
    public static HttpQuality One => new(Scale);
    public static HttpQuality FromPercentage(Percentage value) => FromDouble(value.Value);
    public Percentage ToPercentage() => Percentage.FromDouble(Thousandths / (double)Scale);
    /// <summary>Rejects values requiring rounding. Prefer integer thousandths for calculated weights.</summary>
    public static HttpQuality FromDouble(double value) {
        if(!double.IsFinite(value) || value is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(value));
        int thousandths = (int)Math.Round(value * Scale);
        if(value != thousandths / (double)Scale) throw new ArgumentOutOfRangeException(nameof(value), "HTTP weights permit at most three decimal places; rounding is not implicit.");
        return new(thousandths);
    }
    public static HttpQuality FromDecimal(decimal value) {
        if(value is < 0 or > 1 || decimal.Truncate(value * Scale) != value * Scale) throw new ArgumentOutOfRangeException(nameof(value));
        return new((int)(value * Scale));
    }
    public int GetFormattedLength() => Thousandths is 0 or Scale ? 1 : Thousandths % 100 == 0 ? 3 : Thousandths % 10 == 0 ? 4 : 5;
    /// <summary>On insufficient capacity returns false, writes zero characters and leaves the buffer unchanged.</summary>
    public bool TryFormat(Span<char> destination, out int charsWritten) {
        charsWritten = 0;
        int length = GetFormattedLength();
        if(destination.Length < length) return false;
        if(length == 1) destination[0] = Thousandths == Scale ? '1' : '0';
        else {
            destination[0] = '0'; destination[1] = '.';
            destination[2] = (char)('0' + Thousandths / 100);
            if(length > 3) destination[3] = (char)('0' + Thousandths / 10 % 10);
            if(length > 4) destination[4] = (char)('0' + Thousandths % 10);
        }
        charsWritten = length;
        return true;
    }
    public override string ToString() {
        Span<char> output = stackalloc char[5];
        TryFormat(output, out int written);
        return new(output[..written]);
    }
}
