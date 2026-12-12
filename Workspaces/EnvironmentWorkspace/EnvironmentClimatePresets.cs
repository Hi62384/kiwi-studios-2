using Godot;
using System;

internal static class EnvironmentClimatePresets
{
    internal static readonly string[] WeatherNames={"Choose weather preset…","Clear day","Partly cloudy","Overcast","Light rain","Heavy rain","Thunderstorm","Light snow","Blizzard","Foggy morning","Windstorm","Sandstorm","Hailstorm"};
    internal static readonly string[] SkyNames={"Choose sky preset…","Bright day","Sunrise","Sunset","Twilight","Starry night","Moonlit night","Fantasy sky"};
    internal static readonly string[] SeasonNames={"Choose season preset…","Spring","Summer","Autumn","Winter","Dry season","Wet season"};

    // Surface bakes describe a particular environment's sampled geometry and
    // must not be attached to a portable climate configuration.
    internal static EnvironmentClimate Snapshot(EnvironmentClimate source)
    {
        var copy=source.copy_climate();
        copy.surface_bake=null;
        copy.ResourcePath="";
        return copy;
    }

    internal static void Weather(EnvironmentClimate c,int preset)
    {
        if(preset<1||preset>=WeatherNames.Length)return;
        c.procedural_weather=false;c.schedule_enabled=false;c.custom_weather_enabled=false;
        c.cloud_sky_enabled=true;c.gust_strength=.15;c.wind_turbulence=0;
        var values=preset switch
        {
            1=>(0,0.0,.05,2.0,10000.0,.45),
            2=>(1,.35,.35,4.0,10000.0,.50),
            3=>(1,1.0,.9,5.0,7000.0,.70),
            4=>(2,.35,.65,5.0,4000.0,.80),
            5=>(2,.95,.95,12.0,1200.0,.95),
            6=>(3,1.0,1.0,24.0,800.0,.95),
            7=>(4,.35,.7,3.0,4000.0,.80),
            8=>(4,1.0,1.0,25.0,80.0,.90),
            9=>(5,.8,.7,1.0,120.0,1.0),
            10=>(0,0.0,.3,35.0,8000.0,.45),
            11=>(6,1.0,.5,30.0,80.0,.10),
            _=>(7,.9,.9,18.0,1000.0,.85)
        };
        (c.weather,c.weather_intensity,c.cloud_coverage,c.wind_speed,c.visibility,c.humidity)=values;
        if(preset is 6 or 8 or 10 or 11 or 12){c.gust_strength=.75;c.wind_turbulence=3;}
        if(preset is 7 or 8){c.temperature=-8;c.season=3;c.seasons_follow_calendar=false;c.ground_snow_enabled=true;}
        if(preset is 4 or 5 or 6){c.ground_wetness_enabled=true;c.puddles_enabled=true;c.precipitation_geometry_occlusion=true;c.rain_splash_strength=.8;}
        if(preset==6){c.lightning_enabled=true;c.lightning_bolt=true;}
        if(preset==9){c.time_mode=0;c.time_of_day=7;}
    }

    internal static void Sky(EnvironmentClimate c,int preset)
    {
        if(preset<1||preset>=SkyNames.Length)return;
        c.manual_sun_enabled=false;c.time_mode=0;c.time_paused=false;
        c.time_of_day=preset switch {1=>12,2=>6.5,3=>19,4=>20.5,5=>0,6=>1,_=>18.5};
        c.night_sky_enabled=preset>=4;c.star_brightness=preset==7?3:1;c.star_density=preset==7?1:.5;
        c.moon_phase=preset==6?1:.75;c.moon_size=preset==7?8:2.2;
        c.cloud_sky_enabled=true;c.cloud_coverage=preset==7?.5:.12;
    }

    internal static void Season(EnvironmentClimate c,int preset)
    {
        if(preset<1||preset>=SeasonNames.Length)return;
        c.seasons_follow_calendar=false;c.season_progress=0;c.season_year_length_seconds=0;c.foliage_follows_seasons=true;c.terrain_follows_seasons=true;
        c.season=Math.Min(3,preset-1);
        if(preset==5){c.season=1;c.humidity=.12;c.temperature=25;}
        if(preset==6){c.season=0;c.humidity=.9;c.temperature=20;}
        if(preset==4){c.temperature=-5;c.ground_snow_enabled=true;}
    }
}
