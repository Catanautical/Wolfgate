namespace Content.Shared.Humanoid;

public abstract partial class SharedHumanoidAppearanceSystem
{
    /// <summary>Whether the species has no age: its minAge and maxAge are the same, so every profile is pinned to it.</summary>
    public static bool IsAgeless(Prototypes.SpeciesPrototype species)
    {
        return species.MinAge == species.MaxAge;
    }
}
