using System;
namespace VoK.ReactionTimer;

// DDO Alchemist spell primer colors matching CharacterMostRecentSpellColor (0x1000BEE5).
internal enum PrimerColor
{
    None = 0,
    Gildleaf = 1,
    Ceruleite = 2,
    Crimsonite = 3
}

// Verified DDO engine property IDs for Alchemist level, stance flags, and primer tracking.
internal static class AlchemistPropertyIds
{
    public const uint CharacterAlchemistLevelPropertyId = 0x1000BBE1u;
    public const uint CharacterIsAlchemistGreenPropertyId = 0x1000BD99u;    // Verdanite
    public const uint CharacterIsAlchemistPurplePropertyId = 0x1000BD9Au;   // Orchidium
    public const uint CharacterIsAlchemistOrangePropertyId = 0x1000BD9Bu;   // Pyrite
    public const uint CharacterMostRecentSpellColorPropertyId = 0x1000BEE5u; // 1 = Gildleaf, 2 = Ceruleite, 3 = Crimsonite
    public const uint AlchemistBlueCountPropertyId = 0x1000BD96u;
    public const uint AlchemistRedCountPropertyId = 0x1000BD97u;
    public const uint AlchemistYellowCountPropertyId = 0x1000BD98u;
}

internal static class ReactionMatcher
{
    public const uint CharacterAlchemistLevelPropertyId = AlchemistPropertyIds.CharacterAlchemistLevelPropertyId;
    public const uint CharacterIsAlchemistGreenPropertyId = AlchemistPropertyIds.CharacterIsAlchemistGreenPropertyId;
    public const uint CharacterIsAlchemistPurplePropertyId = AlchemistPropertyIds.CharacterIsAlchemistPurplePropertyId;
    public const uint CharacterIsAlchemistOrangePropertyId = AlchemistPropertyIds.CharacterIsAlchemistOrangePropertyId;
    public const uint CharacterMostRecentSpellColorPropertyId = AlchemistPropertyIds.CharacterMostRecentSpellColorPropertyId;
    public const uint AlchemistBlueCountPropertyId = AlchemistPropertyIds.AlchemistBlueCountPropertyId;
    public const uint AlchemistRedCountPropertyId = AlchemistPropertyIds.AlchemistRedCountPropertyId;
    public const uint AlchemistYellowCountPropertyId = AlchemistPropertyIds.AlchemistYellowCountPropertyId;

    public static Reaction? Match(string name, double? duration)
    {
        // Permanent base reactions must never be mistaken for the 12-second spike.
        if (duration is <= 0 or > 30) return null;
        if (string.IsNullOrWhiteSpace(name)) return null;
        bool spike = name.Contains("spike", StringComparison.OrdinalIgnoreCase);
        if (!spike) return null;
        if (name.Contains("pyrite", StringComparison.OrdinalIgnoreCase)) return Reaction.Pyrite;
        if (name.Contains("orchidium", StringComparison.OrdinalIgnoreCase)) return Reaction.Orchidium;
        if (name.Contains("verdanite", StringComparison.OrdinalIgnoreCase)) return Reaction.Verdanite;
        return name.Contains("reaction", StringComparison.OrdinalIgnoreCase) ? Reaction.Any : null;
    }

    // Matches the persistent base Alchemist Reaction stance (duration <= 0 or > 30s or indefinite)
    // so expired spikes can cue which opposing primer breaks the active stance.
    public static Reaction? MatchBaseStance(string name, double? duration)
    {
        if (duration is > 0 and <= 30) return null;
        if (string.IsNullOrWhiteSpace(name)) return null;
        if (name.Contains("spike", StringComparison.OrdinalIgnoreCase)) return null;
        if (!name.Contains("reaction", StringComparison.OrdinalIgnoreCase)) return null;
        if (name.Contains("pyrite", StringComparison.OrdinalIgnoreCase)) return Reaction.Pyrite;
        if (name.Contains("orchidium", StringComparison.OrdinalIgnoreCase)) return Reaction.Orchidium;
        if (name.Contains("verdanite", StringComparison.OrdinalIgnoreCase)) return Reaction.Verdanite;
        return null;
    }

    // Evaluates authoritative DDO engine stance booleans (Orange=Pyrite, Purple=Orchidium, Green=Verdanite).
    // Returns unambiguous single active stance, or deterministic priority Pyrite > Orchidium > Verdanite.
    public static Reaction EvaluateEngineStance(bool isOrange, bool isPurple, bool isGreen) =>
        isOrange ? Reaction.Pyrite
        : isPurple ? Reaction.Orchidium
        : isGreen ? Reaction.Verdanite
        : Reaction.Any;

    // Maps CharacterMostRecentSpellColor (0x1000BEE5) integer value to PrimerColor.
    public static PrimerColor PrimerColorFromPropertyValue(int? propertyValue) => propertyValue switch
    {
        1 => PrimerColor.Gildleaf,
        2 => PrimerColor.Ceruleite,
        3 => PrimerColor.Crimsonite,
        _ => PrimerColor.None
    };

    // Opposing primer color required to break the current Reaction stance and trigger a new 12s spike.
    public static PrimerColor RequiredPrimerColorFor(Reaction stance) => stance switch
    {
        Reaction.Pyrite => PrimerColor.Ceruleite,
        Reaction.Orchidium => PrimerColor.Gildleaf,
        Reaction.Verdanite => PrimerColor.Crimsonite,
        _ => PrimerColor.None
    };

    // Opposing primer that breaks the current Alchemist Reaction stance to trigger a new 12s spike.
    public static string? NextPrimerFor(Reaction stance) => RequiredPrimerColorFor(stance) switch
    {
        PrimerColor.Ceruleite => "Ceruleite",
        PrimerColor.Gildleaf => "Gildleaf",
        PrimerColor.Crimsonite => "Crimsonite",
        _ => null
    };

    // Combines two distinct DDO Alchemist primer colors into the resulting Reaction stance.
    // Crimsonite + Gildleaf => Pyrite, Crimsonite + Ceruleite => Orchidium, Gildleaf + Ceruleite => Verdanite.
    public static Reaction? CombinePrimers(PrimerColor first, PrimerColor second)
    {
        if (first == PrimerColor.None || second == PrimerColor.None || first == second)
            return null;
        return (first, second) switch
        {
            (PrimerColor.Crimsonite, PrimerColor.Gildleaf) or (PrimerColor.Gildleaf, PrimerColor.Crimsonite) => Reaction.Pyrite,
            (PrimerColor.Crimsonite, PrimerColor.Ceruleite) or (PrimerColor.Ceruleite, PrimerColor.Crimsonite) => Reaction.Orchidium,
            (PrimerColor.Gildleaf, PrimerColor.Ceruleite) or (PrimerColor.Ceruleite, PrimerColor.Gildleaf) => Reaction.Verdanite,
            _ => null
        };
    }

    // Predicts which Reaction spike casting RequiredPrimerColorFor(currentStance) after mostRecentColor will produce.
    public static Reaction? PredictNextSpikeReaction(Reaction currentStance, PrimerColor mostRecentColor)
    {
        PrimerColor required = RequiredPrimerColorFor(currentStance);
        if (required == PrimerColor.None || mostRecentColor == PrimerColor.None)
            return null;
        Reaction? predicted = CombinePrimers(mostRecentColor, required);
        return predicted is { } next && next != currentStance ? next : null;
    }

    // Classifies an Alchemist primer spell name into its PrimerColor (or PrimerColor.None if unrecognized).
    public static PrimerColor ClassifyPrimerSpellName(string? spellName)
    {
        if (string.IsNullOrWhiteSpace(spellName)) return PrimerColor.None;
        string name = spellName.Trim();

        // Explicit primer tags take highest precedence.
        if (name.Contains("crimsonite", StringComparison.OrdinalIgnoreCase)) return PrimerColor.Crimsonite;
        if (name.Contains("gildleaf", StringComparison.OrdinalIgnoreCase)) return PrimerColor.Gildleaf;
        if (name.Contains("ceruleite", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("cerulite", StringComparison.OrdinalIgnoreCase)) return PrimerColor.Ceruleite;

        // Well-known Ceruleite (Blue) defensive/utility Alchemist spells.
        if (name.Contains("stiffen skin", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("elemental skin", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("goldskin", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("liquid courage", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("restorative vial", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("flesh to gold", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("hypnotic combination", StringComparison.OrdinalIgnoreCase))
            return PrimerColor.Ceruleite;

        // Well-known Gildleaf (Yellow) admixture/CC Alchemist spells.
        if (name.Contains("curative admixture", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("flash freeze", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("rapid condensation", StringComparison.OrdinalIgnoreCase) ||
            (name.Contains("admixture", StringComparison.OrdinalIgnoreCase) &&
             (name.Contains("cure", StringComparison.OrdinalIgnoreCase) ||
              name.Contains("heal", StringComparison.OrdinalIgnoreCase) ||
              name.Contains("inflict", StringComparison.OrdinalIgnoreCase) ||
              name.Contains("harm", StringComparison.OrdinalIgnoreCase) ||
              name.Contains("remove", StringComparison.OrdinalIgnoreCase))))
            return PrimerColor.Gildleaf;

        // Well-known Crimsonite (Red) elemental/poison vial & offensive Alchemist spells.
        if (name.Contains("multivial", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("vial smash", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("vial of ", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("venom vial", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("molotov", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("molten gold", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("corrosive dust", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("cinder cloud", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("caustic overload", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("elemental combination", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("gold breath", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("heartstopper", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("heartseeker", StringComparison.OrdinalIgnoreCase))
            return PrimerColor.Crimsonite;

        return PrimerColor.None;
    }
}
