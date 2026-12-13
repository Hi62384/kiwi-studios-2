using Godot;
using System;

// Presentation is separate from precipitation amount, history and bake identity.
internal readonly record struct EnvironmentPrecipitationAppearance(Color Color,bool Unshaded)
{
    internal static EnvironmentPrecipitationAppearance From(EnvironmentClimate? climate,EnvironmentPrecipitationKind kind)
    {
        var fallback=kind switch
        {
            EnvironmentPrecipitationKind.Rain=>new Color(.58f,.74f,.92f,.58f),
            EnvironmentPrecipitationKind.Snow=>new Color(.88f,.94f,1,.9f),
            EnvironmentPrecipitationKind.Hail=>new Color(.76f,.88f,.98f),
            _=>new Color(.66f,.49f,.31f,.42f)
        };
        var color=kind switch
        {
            EnvironmentPrecipitationKind.Rain=>climate?.rain_particle_color??fallback,
            EnvironmentPrecipitationKind.Snow=>climate?.snow_particle_color??fallback,
            EnvironmentPrecipitationKind.Hail=>climate?.hail_particle_color??fallback,
            _=>climate?.dust_particle_color??fallback
        };
        if(!float.IsFinite(color.R)||!float.IsFinite(color.G)||!float.IsFinite(color.B)||!float.IsFinite(color.A)) color=fallback;
        color.A=Math.Clamp(color.A,0,1);
        return new(color,climate?.precipitation_unshaded??false);
    }
}
