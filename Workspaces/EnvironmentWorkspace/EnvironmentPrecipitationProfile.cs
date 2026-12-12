using Godot;
using System;

internal readonly record struct EnvironmentPrecipitationProfile(float RainSize,float RainSpeed,float RainWind,float SnowSize,float SnowSpeed,
    float SnowWind,float SnowFlutter,float HailSize,float HailSpeed,float HailWind,float Density,int PathSamples,bool Water,
    float DustDensity=.65f,float DustSize=1,float DustWind=1)
{
    internal static EnvironmentPrecipitationProfile From(EnvironmentClimate? c)
    {
        static float Range(double v,float fallback,float min,float max)=>double.IsFinite(v)?(float)Math.Clamp(v,min,max):fallback;
        return c==null?new(1,1,.35f,1,1,.9f,1,1,1,.22f,1,1,false):
            new(Range(c.rain_drop_size,1,.1f,4),Range(c.rain_fall_speed,1,.1f,4),Range(c.rain_wind_influence,.35f,0,2),
            Range(c.snow_flake_size,1,.1f,4),Range(c.snow_fall_speed,1,.1f,4),Range(c.snow_wind_influence,.9f,0,2),
            Range(c.snow_flutter,1,0,4),Range(c.hail_pellet_size,1,.1f,4),Range(c.hail_fall_speed,1,.1f,4),
            Range(c.hail_wind_influence,.22f,0,2),Range(c.precipitation_density,1,.1f,1),
            Math.Clamp(c.precipitation_path_samples,1,4),c.precipitation_water_impacts,
            Range(c.dust_particle_density,.65f,0,1),Range(c.dust_particle_size,1,.1f,4),Range(c.dust_wind_influence,1,0,2));
    }

    internal float Size(EnvironmentPrecipitationKind kind)=>kind==EnvironmentPrecipitationKind.Rain?RainSize:kind==EnvironmentPrecipitationKind.Snow?SnowSize:kind==EnvironmentPrecipitationKind.Dust?DustSize:HailSize;
    internal float Speed(EnvironmentPrecipitationKind kind)=>kind==EnvironmentPrecipitationKind.Rain?RainSpeed:kind==EnvironmentPrecipitationKind.Snow?SnowSpeed:kind==EnvironmentPrecipitationKind.Dust?1:HailSpeed;
    internal float Wind(EnvironmentPrecipitationKind kind)=>kind==EnvironmentPrecipitationKind.Rain?RainWind:kind==EnvironmentPrecipitationKind.Snow?SnowWind:kind==EnvironmentPrecipitationKind.Dust?DustWind:HailWind;
}

internal static class EnvironmentPrecipitationTransport
{
    internal static Vector3 Deflect(Vector3 position,Vector3 globalDrift,float fallSpeed,float age,
        float factor,int steps,Func<Vector3,Vector3> sample)
    {
        if(age<=0)return Vector3.Zero;
        var displacement=Vector3.Zero;
        float dt=age/steps;
        for(int i=0;i<steps;i++)
        {
            float remaining=age-(i+.5f)*dt;
            var point=position+(Vector3.Up*fallSpeed-globalDrift)*remaining+displacement;
            displacement+=(sample(point)*factor-globalDrift)*dt;
        }
        return displacement.LimitLength(18);
    }

    // Backtrace a falling particle through a small cached height field. The
    // first sample along the descending trajectory below an obstacle wins.
    internal static bool Impact(Vector3 position,Vector3 velocity,float age,int steps,Func<Vector3,float> heightAt,
        out Vector3 impact,out float sinceImpact)
    {
        impact=Vector3.Zero;sinceImpact=0;
        if(!position.IsFinite()||!velocity.IsFinite()||velocity.Y>=-.01f||!float.IsFinite(age))return false;
        age=Math.Clamp(age,0,4);
        steps=Math.Clamp(steps,1,4);
        for(int i=0;i<=steps;i++)
        {
            float ago=age*(steps-i)/steps;
            var p=position-velocity*ago;
            float height=heightAt(p);
            if(!float.IsFinite(height)||p.Y>height)continue;
            // Refine the contact using the falling trajectory rather than placing the
            // splash directly above the first below-surface sample. This matters for
            // slanted rain: a coarse sample can be several metres past the impact.
            float contactAge=ago+(height-p.Y)/-velocity.Y;
            var contact=position-velocity*contactAge;
            if(contactAge<=age+.0001f)
            {
                float contactHeight=heightAt(contact);
                if(float.IsFinite(contactHeight)&&Math.Abs(contactHeight-height)<.025f)
                {
                    impact=new Vector3(contact.X,contactHeight,contact.Z);
                    sinceImpact=contactAge;
                    return true;
                }
            }
            // Still occlude a particle below the height field, but never produce a
            // roof splash if its actual flight did not intersect that roof's top.
            impact=new Vector3(p.X,height,p.Z);
            sinceImpact=float.PositiveInfinity;
            return true;
        }
        return false;
    }
}
