using Godot;
using Settings = Godot.Collections.Dictionary;

internal static class ParticleEffectRecipes
{
    public static readonly string[] Titles =
    {
        "Sparks and Smoke", "Fire", "Explosion", "Magic Portal", "Rain", "Snow", "Confetti", "Dust",
        "Cartoon Flame", "Falling Leaves", "Glowing Motes", "Smoke Puff", "Lightning",
        "Water Splash", "Rain Splash", "Hail", "Sandstorm", "Ground Mist", "Steam", "Snow Gust", "Embers"
    };

    internal static string Category(int index) => index switch
    {
        0 or 1 or 2 or 8 or 20 => "Fire and impact",
        4 or 5 or 9 or 12 or 15 or 16 or 17 or 19 => "Weather and nature",
        3 or 6 or 10 => "Magic and celebration",
        13 or 14 or 18 => "Water and steam",
        _ => "Smoke and dust"
    };

    public static Settings[] Create(int index, bool is2D)
    {
        double Length(double spatial, double screen) => is2D ? screen : spatial;
        Vector3 Up() => is2D ? Vector3.Down : Vector3.Up;
        Settings Emitter(string title, Color color, double lifetime, double size, double speed)
        {
            var row = ParticleEmitterStack.NewEmitter(is2D, title);
            row["color"] = color;
            row["lifetime"] = lifetime;
            row["size"] = size;
            row["velocity"] = speed;
            return row;
        }

        Settings Fog(string title, Color color)
        {
            var row = Emitter(title, color, 2.4, Length(.20, 16), Length(.9, 45));
            row["gravity"] = Up() * (float)Length(.35, 12);
            row["shape"] = 1;
            row["radius"] = Length(.28, 22);
            row["mesh"] = 1;
            row["sprite"] = true;
            row["end_size"] = 2.6;
            row["turbulence"] = .55;
            return row;
        }

        Settings Sparks()
        {
            var row = Emitter("Sparks", new Color("ffc36b"), .6, Length(.035, 3), Length(4.5, 190));
            row["end_size"] = .15;
            row["additive"] = true;
            row["gradient"] = true;
            row["end_color"] = new Color("b62d0a");
            row["color_transition_speed"] = 1.25;
            row["mesh"] = 3;
            row["canvas_streak"] = is2D;
            row["streak_length"] = 4.0;
            return row;
        }

        switch (index)
        {
            case 0:
                return new[] { Sparks(), Fog("Smoke", new Color(.47f, .5f, .56f, .35f)) };
            case 1:
            {
                var flame = Emitter("Flame", new Color("fff3a9"), .65, Length(.2, 16), Length(2.5, 130));
                flame["end_color"] = new Color("ed4817");
                flame["gradient"] = true;
                flame["end_size"] = .4;
                flame["shape"] = 1;
                flame["radius"] = Length(.18, 14);
                flame["gravity"] = Up() * (float)Length(1.7, 22);
                flame["sprite"] = true;
                flame["mesh"] = 1;
                flame["additive"] = true;
                var smoke = Fog("Smoke", new Color(.29f, .26f, .24f, .42f));
                smoke["start"] = .15;
                smoke["offset"] = Up() * (float)Length(.45, 25);
                return new[] { flame, smoke, Sparks() };
            }
            case 2:
            {
                var blast = Emitter("Flash", new Color("ffe6a2"), .45, Length(.23, 22), Length(7, 330));
                blast["end_color"] = new Color("ee5721");
                blast["gradient"] = true;
                blast["burst"] = true;
                blast["mesh"] = 1;
                blast["sprite"] = true;
                blast["additive"] = true;
                blast["spread"] = 180.0;
                blast["gravity"] = Vector3.Zero;
                var smoke = Fog("Blast cloud", new Color(.43f, .37f, .32f, .58f));
                smoke["start"] = .1;
                smoke["burst"] = true;
                smoke["spread"] = 175.0;
                smoke["velocity"] = Length(2.1, 100);
                var sparks = Sparks();
                sparks["burst"] = true;
                sparks["spread"] = 180.0;
                sparks["amount"] = 108;
                var wave = Emitter("Shockwave", new Color("ffd19dba"), .65, Length(.21, 12), Length(6, 255));
                wave["render_mode"] = 1;
                wave["start"] = .015;
                wave["radius"] = Length(.1, 6);
                if (!is2D) wave["offset"] = Vector3.Up * .01f;
                return new[] { blast, sparks, smoke, wave };
            }
            case 3:
            {
                var portal = Emitter("Rim", new Color("89cbff"), 1.2, Length(.065, 5), Length(.27, 14));
                portal["end_color"] = new Color("b36bff");
                portal["gradient"] = true;
                portal["shape"] = is2D ? 2 : 5;
                portal["radius"] = Length(1.0, 95);
                portal["gravity"] = Vector3.Zero;
                portal["amount"] = 200;
                portal["sprite"] = true;
                portal["mesh"] = 1;
                portal["additive"] = true;
                var glow = Fog("Mist", new Color(.33f, .50f, 1, .22f));
                glow["offset"] = Vector3.Zero;
                glow["radius"] = Length(.8, 75);
                glow["gravity"] = Vector3.Zero;
                return new[] { portal, glow };
            }
            case 4:
            case 5:
            {
                bool rain = index == 4;
                var row = Emitter(rain ? "Rain" : "Snow", rain ? new Color(.68f, .8f, .96f, .65f) : Colors.White,
                    rain ? 1.5 : 4.2, rain ? Length(.035, 2) : Length(.065, 4), rain ? Length(8, 380) : Length(.7, 35));
                row["gravity"] = -Up() * (float)Length(rain ? 9.8 : .35, rain ? 98 : 12);
                row["direction"] = -Up();
                row["shape"] = 3;
                row["radius"] = Length(2.5, 200);
                row["spread"] = rain ? 6.0 : 38.0;
                row["amount"] = 240;
                row["sprite"] = !rain;
                row["mesh"] = rain ? 3 : 1;
                row["turbulence"] = rain ? 0.0 : .6;
                return new[] { row };
            }
            case 6:
            {
                var rows = new Settings[4];
                var colors = new[] { new Color("ff6c93"), new Color("69cced"), new Color("f3cc59"), new Color("9b82ef") };
                for (int i = 0; i < rows.Length; i++)
                {
                    var row = Emitter("Confetti " + (i + 1), colors[i], 2.8, Length(.075, 5), Length(6.1, 270));
                    row["burst"] = true;
                    row["gravity"] = -Up() * (float)Length(4, 80);
                    row["spread"] = 75.0;
                    row["damping"] = .8;
                    row["mesh"] = 2;
                    row["amount"] = 36;
                    rows[i] = row;
                }
                return rows;
            }
            case 8:
            {
                var body = Emitter("Flame silhouettes", new Color("fc5823"), .38, Length(.23, 22), Length(1.45, 110));
                body["amount"] = 42;
                body["gravity"] = Up() * (float)Length(2.1, 45);
                body["spread"] = 18;
                body["end_size"] = .12;
                body["shape"] = 1;
                body["radius"] = Length(.15, 16);
                body["fade"] = false;
                var cores = body.Duplicate(true);
                cores["title"] = "Bright cores";
                cores["color"] = new Color("ffd45a");
                cores["size"] = Length(.13, 11);
                cores["lifetime"] = .26;
                cores["velocity"] = Length(1.04, 75);
                return new[] { body, cores };
            }
            case 9:
            {
                var leaves = Emitter("Drifting leaves", new Color("d88b3f"), 4, Length(.085, 6), Length(.65, 50));
                leaves["shape"] = 3;
                leaves["radius"] = Length(2, 135);
                leaves["direction"] = -Up();
                leaves["gravity"] = -Up() * (float)Length(.35, 14);
                leaves["mesh"] = 2;
                leaves["turbulence"] = .8;
                leaves["wind_influence"] = .4;
                leaves["gradient"] = true;
                leaves["end_color"] = new Color("944821");
                return new[] { leaves };
            }
            case 10:
            {
                var motes = Emitter("Floating motes", new Color("b3ffe2"), 2.8, Length(.055, 5), Length(.4, 25));
                motes["gravity"] = Vector3.Zero;
                motes["shape"] = 1;
                motes["radius"] = Length(1.2, 88);
                motes["turbulence"] = .8;
                motes["sprite"] = true;
                motes["mesh"] = 1;
                motes["additive"] = true;
                motes["end_size"] = .22;
                return new[] { motes };
            }
            case 11:
            {
                var puff = Fog("Smoke puff", new Color(.52f, .56f, .62f, .43f));
                puff["amount"] = 38;
                puff["burst"] = true;
                puff["lifetime"] = 1.45;
                puff["spread"] = 80;
                puff["end_size"] = 3.5;
                return new[] { puff };
            }
            case 12:
            {
                var bolt = Emitter("Forked bolt", new Color("a1d6ff"), .55, Length(.065, 4), 0);
                bolt["render_mode"] = ParticleBolt.LayerKind;
                bolt["offset"] = Up() * (float)Length(1.6, 110);
                bolt["bolt_end"] = Vector3.Right * (float)Length(.48, 38);
                bolt["bolt_branches"] = 4;
                bolt["bolt_light_energy"] = 2.5;
                return new[] { bolt };
            }
            case 13:
            case 14:
            {
                bool rain = index == 14;
                var droplets = Emitter("Arcing droplets", new Color("a6e8ffca"), rain ? .38 : .85,
                    Length(rain ? .016 : .04, rain ? 2 : 4.5), Length(rain ? 1.8 : 4.2, rain ? 90 : 245));
                droplets["direction"] = Up();
                droplets["gravity"] = -Up() * (float)Length(9.8, 365);
                droplets["spread"] = rain ? 70.0 : 58.0;
                droplets["amount"] = rain ? 18 : 80;
                droplets["burst"] = true;
                droplets["mesh"] = 3;
                droplets["end_size"] = .55;
                var ripple = Emitter("Surface ripple", new Color("a6dbff8c"), rain ? .38 : .9, Length(.018, 2),
                    Length(rain ? .95 : 3.0, rain ? 67 : 197));
                ripple["render_mode"] = 1;
                ripple["radius"] = Length(rain ? .025 : .11, rain ? 2.5 : 10);
                if (!is2D) ripple["offset"] = Up() * .015f;
                if (rain) return new[] { droplets, ripple };

                var mist = Fog("Splash mist", new Color("caefff5c"));
                mist["start"] = .1;
                mist["velocity"] = Length(.7, 36);
                mist["burst"] = true;
                mist["amount"] = 50;
                mist["lifetime"] = .92;
                mist["radius"] = Length(.15, 10);
                return new[] { droplets, ripple, mist };
            }
            case 15:
            {
                var hail = Emitter("Ice pellets", new Color("d7eef7"), 1.2, Length(.05, 4), Length(9, 320));
                hail["direction"] = -Up();
                hail["gravity"] = -Up() * (float)Length(9.8, 320);
                hail["shape"] = 3;
                hail["radius"] = Length(2.5, 180);
                hail["mesh"] = 0;
                hail["spread"] = 12.0;
                hail["amount"] = 160;
                hail["wind_influence"] = .18;
                return new[] { hail };
            }
            case 16:
            {
                var haze = Fog("Sand haze", new Color("b68d5f68"));
                haze["shape"] = 3;
                haze["direction"] = Vector3.Right;
                haze["velocity"] = Length(4.6, 255);
                haze["gravity"] = Vector3.Zero;
                haze["radius"] = Length(1.3, 90);
                haze["wind_influence"] = .85;
                haze["spread"] = 14.0;
                haze["size"] = Length(.47, 42);
                haze["amount"] = 72;
                var grains = Emitter("Fast grains", new Color("e8c08a99"), .8, Length(.023, 2), Length(6.5, 320));
                grains["shape"] = 3;
                grains["radius"] = Length(1.35, 92);
                grains["direction"] = Vector3.Right;
                grains["gravity"] = -Up() * (float)Length(.8, 31);
                grains["spread"] = 14.0;
                grains["wind_influence"] = 1.0;
                grains["mesh"] = 3;
                grains["amount"] = 140;
                return new[] { haze, grains };
            }
            case 17:
            case 18:
            {
                bool steam = index == 18;
                var vapor = Fog(steam ? "Rising vapor" : "Drifting mist", new Color(steam ? "e2e8ed65" : "baedff37"));
                vapor["direction"] = steam ? Up() : Vector3.Right;
                vapor["gravity"] = steam ? Up() * (float)Length(.32, 12) : Vector3.Zero;
                vapor["shape"] = steam ? 1 : 3;
                vapor["radius"] = Length(steam ? .17 : .75, steam ? 12 : 48);
                vapor["lifetime"] = steam ? 1.7 : 3.2;
                vapor["velocity"] = Length(steam ? 1.4 : .55, steam ? 62 : 38);
                vapor["size"] = Length(steam ? .18 : .61, steam ? 16 : 44);
                vapor["spread"] = steam ? 15.0 : 8.0;
                vapor["wind_influence"] = steam ? .4 : .8;
                vapor["amount"] = 58;
                return new[] { vapor };
            }
            case 19:
            {
                var gust = Emitter("Wind-driven snow", new Color("e1f1ffcc"), 2.8, Length(.052, 4), Length(3.6, 165));
                gust["shape"] = 3;
                gust["radius"] = Length(1.5, 100);
                gust["direction"] = (Vector3.Right - Up() * .24f).Normalized();
                gust["gravity"] = -Up() * (float)Length(.34, 18);
                gust["wind_influence"] = 1.0;
                gust["spread"] = 22.0;
                gust["turbulence"] = 1.2;
                gust["mesh"] = 1;
                gust["sprite"] = true;
                gust["amount"] = 166;
                return new[] { gust };
            }
            case 20:
            {
                var embers = Sparks();
                embers["title"] = "Drifting embers";
                embers["direction"] = Up();
                embers["gravity"] = Up() * (float)Length(.4, 18);
                embers["velocity"] = Length(1.2, 65);
                embers["lifetime"] = 1.8;
                embers["gradient"] = true;
                embers["end_color"] = new Color("b83415");
                embers["wind_influence"] = .65;
                embers["turbulence"] = .55;
                embers["shape"] = 1;
                embers["radius"] = Length(.3, 24);
                return new[] { embers };
            }
            default:
                return new[] { Fog("Dust", new Color(.68f, .54f, .38f, .45f)) };
        }
    }
}
