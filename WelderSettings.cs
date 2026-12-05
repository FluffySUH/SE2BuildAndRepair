using System.Globalization;
using System.Text.RegularExpressions;

namespace SE2BuildAndRepair;

internal enum WorkMode { WeldFirst, GrindFirst, WeldOnly, GrindOnly }
internal enum WeldMode { Full, Functional, Skeleton }
internal enum SearchMode { Everything, OwnShip }
internal enum GrindOrder { Nearest, Farthest, SmallestGrid }

/// <summary>A paint colour, coarse enough to survive being written into a name.</summary>
internal readonly record struct Paint(byte H, byte S, byte V)
{
    public static Paint Of(float h, float s, float v) => new(Byte(h), Byte(s), Byte(v));

    private static byte Byte(float part) => (byte)Math.Clamp((int)MathF.Round(part * 255), 0, 255);

    /// <summary>Same colour, give or take rounding. Hue is a circle, and means nothing for greys and black.</summary>
    public bool Matches(Paint other)
    {
        int hue = Math.Abs(H - other.H);
        bool grey = Math.Max(S, other.S) <= 2 || Math.Max(V, other.V) <= 2;
        return (grey || Math.Min(hue, 255 - hue) <= 1) && Math.Abs(S - other.S) <= 1 && Math.Abs(V - other.V) <= 1;
    }
}

/// <summary>One line of the priority list: an index in <see cref="WelderSettings.ClassNames"/>.</summary>
internal readonly record struct Priority(int Class, bool On);

/// <summary>
/// Everything a player can set on one welder. It is kept in the welder's name ("[Repair 50 #code]"), which is
/// saved with the world and with blueprints, so nothing else has to be. "[Repair]" and "[Repair 30]" typed by
/// hand work too. No game types here.
/// </summary>
internal sealed record WelderSettings
{
    public const int MinReach = 5, MaxReach = 150, MaxOffset = 200, OffsetStep = 5;

    /// <summary>Kinds of block, in the order welders prefer them unless told otherwise.</summary>
    public static readonly IReadOnlyList<string> ClassNames =
    [
        "Energy", "Production", "Logistics", "Movement", "Control", "Mechanical", "Tools", "Weapons", "Communication",
        "Automation", "Respawn", "Entrances", "Illumination", "Other", "Structural", "Armor", "Decor",
    ];
    public const int OtherClass = 13;

    private static readonly IReadOnlyList<Priority> DefaultPriorities = Enumerable.Range(0, ClassNames.Count).Select(i => new Priority(i, true)).ToArray();

    /// <summary>Half the size of the work area along each axis of the welder, in metres.</summary>
    public int ReachX { get; init; } = 50;
    public int ReachY { get; init; } = 50;
    public int ReachZ { get; init; } = 50;
    public int OffsetX { get; init; }
    public int OffsetY { get; init; }
    public int OffsetZ { get; init; }
    public bool ShowArea { get; init; }

    public WorkMode Work { get; init; }
    public WeldMode Weld { get; init; }
    public SearchMode Search { get; init; }
    public bool Projections { get; init; } = true;
    public Paint? IgnoreColour { get; init; }
    public IReadOnlyList<Priority> Priorities { get; init; } = DefaultPriorities;

    // Grinding destroys things, so nothing is ground until the player picks something.
    public Paint? GrindColour { get; init; }
    public bool GrindUnowned { get; init; }
    public bool GrindNeutral { get; init; }
    public bool GrindHostile { get; init; }
    public bool DisableOnly { get; init; }
    public GrindOrder Order { get; init; }

    public bool Collect { get; init; } = true;
    public bool CollectWhenIdle { get; init; }
    public bool Push { get; init; } = true;

    public bool MayWeld => Work != WorkMode.GrindOnly;
    public bool MayGrind => Work != WorkMode.WeldOnly && (GrindColour != null || GrindUnowned || GrindNeutral || GrindHostile);

    public static WelderSettings ForRange(float range)
    {
        int reach = (int)Math.Clamp(MathF.Round(range), MinReach, MaxReach);
        return new WelderSettings { ReachX = reach, ReachY = reach, ReachZ = reach };
    }

    public bool Equals(WelderSettings? other) => other != null && Encode(true).SequenceEqual(other.Encode(true));

    public override int GetHashCode() => HashCode.Combine(ReachX, ReachY, ReachZ, Work, Weld, Collect);

    /// <summary>Place in the priority list for a block of these classes, or null when all of them are off.</summary>
    public int? RankOf(IReadOnlyList<int> classes)
    {
        for (int i = 0; i < Priorities.Count; i++)
            if (Priorities[i].On && classes.Contains(Priorities[i].Class))
                return i;
        return null;
    }

    public WelderSettings Move(int index, int by)
    {
        int to = index + by;
        if (index < 0 || index >= Priorities.Count || to < 0 || to >= Priorities.Count)
            return this;
        var list = Priorities.ToArray();
        (list[index], list[to]) = (list[to], list[index]);
        return this with { Priorities = list };
    }

    public WelderSettings Switch(int index)
    {
        if (index < 0 || index >= Priorities.Count)
            return this;
        var list = Priorities.ToArray();
        list[index] = list[index] with { On = !list[index].On };
        return this with { Priorities = list };
    }

    // ---- in a name ------------------------------------------------------------------------

    private static readonly Regex Tag = new(@"\s*\[\s*repair(?<off>\s+off)?(?:[:\s]*(?<range>\d+(?:\.\d+)?)\s*m?)?(?:\s*#(?<code>[A-Za-z0-9_-]+))?\s*\]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The settings in a name, and whether the welder is a build and repair system at all.</summary>
    public static (bool On, WelderSettings Settings) Read(string? name, float defaultRange)
    {
        var match = Tag.Match(name ?? "");
        float range = match.Groups["range"].Success && float.TryParse(match.Groups["range"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float asked)
            ? asked : defaultRange;
        var settings = ForRange(range);
        if (match.Groups["code"].Success)
            settings = Decode(match.Groups["code"].Value, settings) ?? settings;
        return (match.Success && !match.Groups["off"].Success, settings);
    }

    public static string NameWithoutTag(string name) => Tag.Replace(name, "").Trim();

    /// <summary>The name with its tag replaced. Everything else in it stays as it is.</summary>
    public static string Write(string? name, bool on, WelderSettings settings, float defaultRange)
    {
        string rest = Tag.Replace(name ?? "", "");
        if (!on && settings.Equals(ForRange(defaultRange)))
            return rest;
        bool cube = settings.IsCube;
        string code = settings.Equals(ForRange(settings.ReachX)) ? "" : " #" + Base64(settings.Encode(!cube));
        return $"{rest} [Repair{(on ? "" : " off")}{(cube ? " " + settings.ReachX.ToString(CultureInfo.InvariantCulture) : "")}{code}]".TrimStart();
    }

    private bool IsCube => ReachX == ReachY && ReachY == ReachZ;

    private const byte Version = 1;

    [Flags]
    private enum Parts : byte { Reach = 1, Offset = 2, Ignore = 4, Grind = 8, Priority = 16 }

    private byte[] Encode(bool withReach)
    {
        bool offset = OffsetX != 0 || OffsetY != 0 || OffsetZ != 0;
        bool priority = !Priorities.SequenceEqual(DefaultPriorities);
        var parts = (withReach ? Parts.Reach : 0) | (offset ? Parts.Offset : 0) | (IgnoreColour != null ? Parts.Ignore : 0)
            | (GrindColour != null ? Parts.Grind : 0) | (priority ? Parts.Priority : 0);
        var bytes = new List<byte>
        {
            Version, (byte)parts,
            (byte)((int)Work | (int)Weld << 2 | (int)Search << 4 | Bit(Projections, 5) | Bit(Push, 6) | Bit(Collect, 7)),
            (byte)((int)Order | Bit(CollectWhenIdle, 2) | Bit(ShowArea, 3) | Bit(GrindUnowned, 4) | Bit(GrindNeutral, 5) | Bit(GrindHostile, 6) | Bit(DisableOnly, 7)),
        };
        if (withReach)
            bytes.AddRange([(byte)ReachX, (byte)ReachY, (byte)ReachZ]);
        if (offset)
            bytes.AddRange([(byte)(sbyte)(OffsetX / OffsetStep), (byte)(sbyte)(OffsetY / OffsetStep), (byte)(sbyte)(OffsetZ / OffsetStep)]);
        if (IgnoreColour is { } ignore)
            bytes.AddRange([ignore.H, ignore.S, ignore.V]);
        if (GrindColour is { } grind)
            bytes.AddRange([grind.H, grind.S, grind.V]);
        if (priority)
            bytes.AddRange(Priorities.Select(p => (byte)(p.Class | (p.On ? 0 : 0x80))));
        ushort sum = Checksum(bytes);
        bytes.Add((byte)sum);
        bytes.Add((byte)(sum >> 8));
        return bytes.ToArray();

        static int Bit(bool value, int at) => value ? 1 << at : 0;
    }

    /// <summary>Null when the code is damaged, for example cut short while renaming the block.</summary>
    private static WelderSettings? Decode(string code, WelderSettings start)
    {
        byte[] bytes;
        try { bytes = Convert.FromBase64String(code.Replace('-', '+').Replace('_', '/').PadRight((code.Length + 3) / 4 * 4, '=')); }
        catch (FormatException) { return null; }
        if (bytes.Length < 6 || bytes[0] != Version)
            return null;
        var body = bytes[..^2];
        if (Checksum(body) != (bytes[^2] | bytes[^1] << 8))
            return null;
        var parts = (Parts)body[1];
        int a = body[2], b = body[3], at = 4;
        int length = at + (parts.HasFlag(Parts.Reach) ? 3 : 0) + (parts.HasFlag(Parts.Offset) ? 3 : 0) + (parts.HasFlag(Parts.Ignore) ? 3 : 0)
            + (parts.HasFlag(Parts.Grind) ? 3 : 0) + (parts.HasFlag(Parts.Priority) ? ClassNames.Count : 0);
        if (body.Length != length)
            return null;
        var weld = (WeldMode)(a >> 2 & 3);
        var order = (GrindOrder)(b & 3);
        if (!Enum.IsDefined(weld) || !Enum.IsDefined(order))
            return null;
        var result = start with
        {
            Work = (WorkMode)(a & 3), Weld = weld, Search = (SearchMode)(a >> 4 & 1), Projections = Has(a, 5), Push = Has(a, 6), Collect = Has(a, 7),
            Order = order, CollectWhenIdle = Has(b, 2), ShowArea = Has(b, 3), GrindUnowned = Has(b, 4), GrindNeutral = Has(b, 5), GrindHostile = Has(b, 6), DisableOnly = Has(b, 7),
        };
        if (parts.HasFlag(Parts.Reach))
            result = result with { ReachX = Reach(body[at++]), ReachY = Reach(body[at++]), ReachZ = Reach(body[at++]) };
        if (parts.HasFlag(Parts.Offset))
            result = result with { OffsetX = Offset(body[at++]), OffsetY = Offset(body[at++]), OffsetZ = Offset(body[at++]) };
        if (parts.HasFlag(Parts.Ignore))
            result = result with { IgnoreColour = new Paint(body[at++], body[at++], body[at++]) };
        if (parts.HasFlag(Parts.Grind))
            result = result with { GrindColour = new Paint(body[at++], body[at++], body[at++]) };
        if (parts.HasFlag(Parts.Priority))
        {
            var list = body[at..].Select(p => new Priority(p & 0x7F, (p & 0x80) == 0)).ToArray();
            if (!list.Select(p => p.Class).Order().SequenceEqual(Enumerable.Range(0, ClassNames.Count)))
                return null;
            result = result with { Priorities = list };
        }
        return result;

        static bool Has(int value, int at) => (value >> at & 1) != 0;
        static int Reach(byte value) => Math.Clamp((int)value, MinReach, MaxReach);
        static int Offset(byte value) => Math.Clamp((sbyte)value * OffsetStep, -MaxOffset, MaxOffset);
    }

    private static string Base64(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static ushort Checksum(IReadOnlyList<byte> bytes)
    {
        uint hash = 2166136261;
        foreach (byte value in bytes)
            hash = (hash ^ value) * 16777619;
        return (ushort)(hash ^ hash >> 16);
    }
}
