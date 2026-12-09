using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiAudioSynthesis : RefCounted
{
    public const double MAX_SECONDS = 60.0;
    public const long MAX_LAYERS = 32;
    public static GArray CATALOG => Json.ParseString("""[["punch", "Punch", "Impacts", "thump", 0.35, 96.0, 0.45, 0.45, "Pitched body transient and short filtered air burst."], ["metal_impact", "Metal impact", "Impacts", "metal", 1.5, 330.0, 0.65, 0.5, "Inharmonic resonator bank with a sharp excitation."], ["wood_impact", "Wood impact", "Impacts", "wood", 0.5, 190.0, 0.45, 0.5, "Damped wooden modal resonances and a knock."], ["glass_impact", "Glass impact", "Impacts", "glass", 1.8, 780.0, 0.7, 0.5, "Bright, unevenly spaced ringing modes."], ["explosion", "Explosion", "Impacts", "explosion", 2.5, 48.0, 0.55, 0.65, "Low impact, changing-bandwidth blast and scattered debris."], ["distant_explosion", "Distant explosion", "Impacts", "explosion", 4.0, 32.0, 0.15, 0.4, "Soft low-frequency blast with a long rumbling body."], ["whoosh", "Whoosh", "Movement", "whoosh", 0.7, 650.0, 0.65, 0.5, "Moving band-pass air and a weak tonal trajectory."], ["footsteps", "Footstep-like impacts", "Movement", "steps", 2.0, 100.0, 0.35, 0.55, "Alternating foot impacts with a textured sole contact."], ["rolling", "Rolling object", "Movement", "roll", 2.0, 120.0, 0.45, 0.55, "Accelerating uneven contacts with a resonating body."], ["jump", "Jump", "Movement", "jump", 0.45, 210.0, 0.5, 0.5, "Upward pitch envelope and a springy harmonic body."], ["wood_creak", "Wood creak", "Materials and Foley", "creak", 1.4, 130.0, 0.4, 0.55, "Irregular stick-slip excitation of wooden resonances."], ["metal_scrape", "Metal scraping", "Materials and Foley", "scrape", 1.7, 470.0, 0.7, 0.6, "Rough excitation through metallic resonances."], ["glass_break", "Glass breaking", "Materials and Foley", "shatter", 1.7, 1200.0, 0.8, 0.8, "Initial crack followed by randomized ringing fragments."], ["fabric_rustle", "Fabric rustle", "Materials and Foley", "rustle", 1.4, 800.0, 0.35, 0.55, "Clustered soft grains with changing friction."], ["paper_crumple", "Paper crumple", "Materials and Foley", "crackle", 1.1, 1500.0, 0.8, 0.8, "Dense short buckling transients over a papery body."], ["wind", "Wind", "Nature", "wind", 5.0, 240.0, 0.4, 0.45, "Slowly changing filtered gusts and tonal whistling."], ["rain", "Rain", "Nature", "rain", 5.0, 1200.0, 0.6, 0.7, "Distributed droplet resonances over a fine diffuse bed."], ["thunder", "Thunder", "Nature", "thunder", 5.0, 32.0, 0.4, 0.7, "Crack, multiple delayed low bodies and rolling rumble."], ["water", "Flowing water", "Nature", "water", 5.0, 550.0, 0.5, 0.65, "Bubbling, pitch-falling grains and a running-water bed."], ["fire", "Crackling fire", "Nature", "fire", 5.0, 280.0, 0.5, 0.65, "Low flame movement and sparse bright crackles."], ["insects", "Insect ambience", "Nature", "insects", 5.0, 3200.0, 0.4, 0.6, "Several amplitude-modulated chirping voices."], ["laser", "Laser", "Science Fiction", "laser", 0.65, 1500.0, 0.65, 0.5, "Band-limited harmonic oscillator with a falling pitch sweep."], ["plasma", "Plasma shot", "Science Fiction", "plasma", 0.9, 210.0, 0.7, 0.6, "FM core, ring modulation and an electric transient."], ["charge", "Charging weapon", "Science Fiction", "charge", 2.5, 140.0, 0.55, 0.6, "Accelerating FM pulses with a rising energy envelope."], ["force_field", "Force field", "Science Fiction", "field", 4.0, 150.0, 0.6, 0.5, "Detuned additive voices with ring-modulated movement."], ["sparkle", "Magic sparkle", "Magic and Fantasy", "sparkle", 2.0, 880.0, 0.65, 0.6, "Seeded pentatonic bell grains with individual decay."], ["spell", "Spell cast", "Magic and Fantasy", "spell", 1.8, 440.0, 0.6, 0.65, "Rising resonant sweep resolving into harmonic chimes."], ["enchantment", "Enchantment", "Magic and Fantasy", "enchant", 3.0, 330.0, 0.5, 0.5, "Slow harmonic shimmer with soft struck overtones."], ["whisper", "Supernatural whisper-like", "Magic and Fantasy", "whisper", 3.0, 400.0, 0.5, 0.55, "Moving formant-shaped air; does not synthesize speech."], ["drone", "Low horror drone", "Horror", "drone", 6.0, 49.0, 0.5, 0.55, "Slow detuned low partials and a beating dissonant overtone."], ["sting", "Dissonant sting", "Horror", "sting", 1.8, 220.0, 0.75, 0.6, "A sharply struck close-interval cluster."], ["heartbeat", "Heartbeat", "Horror", "heartbeat", 4.0, 56.0, 0.3, 0.5, "Paired differently voiced body pulses."], ["reverse_swell", "Reverse swell", "Horror", "reverse", 3.0, 150.0, 0.55, 0.5, "Reverse-shaped modal energy with a controlled final fade."], ["boing", "Cartoon boing", "Cartoon and Comedy", "boing", 1.2, 180.0, 0.65, 0.6, "Damped elastic pitch oscillation and spring harmonics."], ["pop", "Pop", "Cartoon and Comedy", "pop", 0.16, 440.0, 0.4, 0.5, "Fast descending hollow resonance."], ["slide_whistle", "Slide whistle", "Cartoon and Comedy", "whistle", 1.2, 650.0, 0.55, 0.5, "Smooth curved pitch glide with gentle breath."], ["rubber", "Rubber stretch", "Cartoon and Comedy", "rubber", 1.3, 125.0, 0.6, 0.55, "Nonlinear pitch stretch and resonant harmonic squeak."], ["ui_click", "Click", "User Interface", "click", 0.09, 1100.0, 0.5, 0.4, "Tiny damped dual-resonance click."], ["ui_confirm", "Confirm", "User Interface", "confirm", 0.45, 660.0, 0.5, 0.4, "Two clear upward harmonic tones."], ["ui_cancel", "Cancel", "User Interface", "cancel", 0.45, 520.0, 0.4, 0.4, "Two descending muted tones."], ["ui_notify", "Notification", "User Interface", "notify", 0.9, 780.0, 0.5, 0.4, "Three short rounded bell notes."], ["riser", "Riser", "Music and Cinematic Transitions", "riser", 4.0, 110.0, 0.65, 0.65, "Rising harmonic stack, opening filter and accelerating pulses."], ["sub_drop", "Sub drop", "Music and Cinematic Transitions", "subdrop", 2.5, 130.0, 0.3, 0.6, "Exponential low-frequency pitch drop with a smooth tail."], ["reverse_cymbal", "Reverse cymbal", "Music and Cinematic Transitions", "cymbal", 3.0, 700.0, 0.7, 0.55, "Rising inharmonic resonances and high-frequency diffusion."], ["logo_sting", "Logo sting", "Music and Cinematic Transitions", "logo", 2.6, 330.0, 0.6, 0.55, "Timed consonant bell voicing with a soft low foundation."], ["motor", "Motor", "Mechanical", "motor", 3.0, 70.0, 0.55, 0.6, "Periodic engine harmonics with speed flutter and air."], ["servo", "Servo", "Mechanical", "servo", 1.5, 420.0, 0.65, 0.5, "Stepped motor speed, harmonic whine and movement envelope."], ["gear", "Gear movement", "Mechanical", "gear", 2.0, 210.0, 0.6, 0.55, "Repeated toothed contacts exciting metallic modes."], ["hydraulic", "Hydraulic movement", "Mechanical", "hydraulic", 2.0, 200.0, 0.4, 0.65, "Pressurized filtered air and a changing pump fundamental."], ["sample_grains", "Sample granulator", "Samples", "sample", 3.0, 440.0, 0.5, 0.5, "Overlapping Hann-windowed grains from a supplied PCM sample."]]""").AsGodotArray();
    public static Godot.Collections.Array<Settings> presets()
    {
        using var operations = new AudioSynthesisOperations();
        return operations.presets();
    }

    public static Settings _parameter(string id, string label, double value, double low, double high)
    {
        using var operations = new AudioSynthesisOperations();
        return operations.parameter(id, label, value, low, high);
    }

    public static Settings preset(string id)
    {
        using var operations = new AudioSynthesisOperations();
        return operations.preset(id);
    }

    public static Settings default_settings(string id)
    {
        using var operations = new AudioSynthesisOperations();
        return operations.default_settings(id);
    }

    public static double finite(Variant value, double fallback)
    {
        using var operations = new AudioSynthesisOperations();
        return operations.finite(value, fallback);
    }

    public static AudioStreamWav? generate(string id, Settings settings, long seed_value = 1, long rate = 44100, RefCounted? job = null)
    {
        using var operations = new AudioSynthesisOperations();
        return operations.generate(id, settings, seed_value, (int)rate, job);
    }

    public static double wave(double phase, double step, string shape, double pulse_width = 0.5)
    {
        using var operations = new AudioSynthesisOperations();
        return operations.wave(phase, step, shape, pulse_width);
    }

    public static double _blep(double t, double step)
    {
        using var operations = new AudioSynthesisOperations();
        return operations.blep(t, step);
    }

    public static double modulation(GArray modulators, string target, double t, double duration, long seed_value = 1)
    {
        using var operations = new AudioSynthesisOperations();
        return operations.modulation(modulators, target, t, duration, seed_value);
    }

    public static AudioStreamWav? pcm(float[] samples, long rate, bool stereo = false)
    {
        using var operations = new AudioSynthesisOperations();
        return operations.pcm(samples, (int)rate, stereo);
    }

    public static AudioStreamWav? layer(GArray layers, long rate = 44100)
    {
        using var operations = new AudioSynthesisOperations();
        return operations.layer(layers, (int)rate);
    }

    public static Godot.Collections.Array<AudioStreamWav> variations(string id, Settings settings, long seed_value, long count = 4, long rate = 44100)
    {
        using var operations = new AudioSynthesisOperations();
        return operations.variations(id, settings, seed_value, (int)count, (int)rate);
    }

    public static Error save_preset(string path, Settings data)
    {
        using var operations = new AudioSynthesisOperations();
        return operations.save_preset(path, data);
    }

    public static Settings load_preset(string path)
    {
        using var operations = new AudioSynthesisOperations();
        return operations.load_preset(path);
    }
}
