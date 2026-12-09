using Godot;
using System;
using Settings = Godot.Collections.Dictionary;

internal sealed class EnvironmentThunderRuntime
{
    private string _path = "";
    private AudioStream? _stream;
    private AudioStreamPlayer? _player;
    private (long Slot, long Weather, int Overrides, Vector3 Location)? _lastCue;
    private long? _playingSlot;
    private float _storm;

    internal AudioStreamPlayer? Player => _player;

    internal void Sync(KiwiEnvironmentRuntime owner, EnvironmentClimate climate, Vector3 localPosition,
        double time, long weatherStamp, Settings overrides, bool playing)
    {
        double audioTime = time - climate.thunder_delay;
        if (!playing || climate.thunder_audio.Length == 0 ||
            EnvironmentClimateOperations.RecentStrike(climate, audioTime) is not { } strike)
        {
            Stop();
            return;
        }
        if (_path != climate.thunder_audio)
        {
            Stop();
            _path = climate.thunder_audio;
            _stream = ActorAudio.source(_path);
            _lastCue = null;
        }
        double elapsed = audioTime - strike.Time;
        if (_stream == null || elapsed >= _stream.GetLength())
        {
            Stop();
            return;
        }
        var cue = (strike.Slot, weatherStamp, GD.Hash(overrides), localPosition.Snapped(Vector3.One * 4));
        if (_lastCue != cue)
        {
            _lastCue = cue;
            using var weather = climate.evaluate(localPosition, strike.Time, double.NaN, overrides);
            _storm = weather.TryGetValue("storm", out var intensity) ? intensity.AsSingle() : 0;
        }
        if (!(_storm > .001f))
        {
            Stop();
            return;
        }
        if (_player == null)
        {
            _player = new AudioStreamPlayer { Name = "Climate Thunder" };
            owner.AddChild(_player);
        }
        if (_player.Stream != _stream) _player.Stream = _stream;
        _player.VolumeDb = (float)climate.thunder_gain + Mathf.LinearToDb(Math.Clamp(_storm, .001f, 1));
        if (_playingSlot != strike.Slot || !_player.Playing || Math.Abs(_player.GetPlaybackPosition() - elapsed) > .25)
        {
            _playingSlot = strike.Slot;
            _player.Play((float)elapsed);
        }
    }

    internal void Stop()
    {
        if (_player?.Playing == true) _player.Stop();
        _playingSlot = null;
    }

    internal void Release()
    {
        Stop();
        _player?.QueueFree();
        _player = null;
        _lastCue = null;
        _stream = null;
        _path = "";
    }
}
