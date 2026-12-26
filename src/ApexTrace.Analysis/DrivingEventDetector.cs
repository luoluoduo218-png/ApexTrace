using ApexTrace.Core;

namespace ApexTrace.Analysis;

public sealed class DrivingEventDetector
{
    public IReadOnlyList<DrivingEvent> Detect(IReadOnlyList<TelemetrySample> samples)
    {
        var events = new List<DrivingEvent>();
        if (samples.Count < 2) return events;
        var brake = new Switch(.02, .05, .03, DrivingEventType.BrakeStarted);
        var throttle = new Switch(.02, .05, .03, DrivingEventType.ThrottleStarted);
        var full = new Switch(.90, .95, .10, DrivingEventType.FullThrottle);
        var turn = new Switch(.045, .075, .08, DrivingEventType.TurnIn);
        var lastAbs = double.NegativeInfinity;
        var lastTc = double.NegativeInfinity;
        var gapLimit = samples.Zip(samples.Skip(1), (a, b) => b.SessionElapsedSeconds - a.SessionElapsedSeconds)
            .Take(100).Count(dt => dt is > 0 and < .1) >= Math.Min(5, samples.Count - 1) ? .25 : 1;
        var previous = samples[0];
        foreach (var current in samples)
        {
            var dt = current.SessionElapsedSeconds - previous.SessionElapsedSeconds;
            var newLap = current.LapNumber == previous.LapNumber + 1;
            var reset = dt < 0 || dt > gapLimit || current.LapNumber != previous.LapNumber;
            if (newLap && dt is >= 0 and <= 1)
            {
                events.Add(Create(previous, DrivingEventType.LapCompleted, previous.LapNumber, "Consecutive lap samples confirmed"));
                events.Add(Create(current, DrivingEventType.LapStarted, current.LapNumber, "LMU lap number changed"));
            }
            if (reset)
            {
                lastAbs = lastTc = double.NegativeInfinity;
                brake.Reset(); throttle.Reset(); full.Reset(); turn.Reset();
            }
            brake.Update(current, current.Brake, events, dt);
            throttle.Update(current, current.Throttle, events, dt);
            full.Update(current, current.Throttle, events, dt);
            turn.Update(current, Math.Abs(current.Steering), events, dt);
            if (!reset)
            {
                if (current.AbsActive && !previous.AbsActive && current.SessionElapsedSeconds - lastAbs > .2)
                    events.Add(Create(current, DrivingEventType.AbsActivation, 1, "LMU ABS active"));
                if (current.TcActive && !previous.TcActive && current.SessionElapsedSeconds - lastTc > .2)
                    events.Add(Create(current, DrivingEventType.TcActivation, 1, "LMU TC active"));
                if (current.Gear != previous.Gear)
                    events.Add(Create(current, DrivingEventType.GearShift, current.Gear, "LMU gear changed"));
                if (current.Scoring is { } score && previous.Scoring is { } prior && score.InPits != prior.InPits)
                    events.Add(Create(current, score.InPits ? DrivingEventType.PitEntry : DrivingEventType.PitExit,
                        score.InPits ? 1 : 0, "LMU pit lane flag"));
            }
            if (current.AbsActive) lastAbs = current.SessionElapsedSeconds;
            if (current.TcActive) lastTc = current.SessionElapsedSeconds;
            previous = current;
        }
        return events.OrderBy(e => e.SessionElapsedSeconds).ToArray();
    }

    private sealed class Switch(double low, double high, double hold, DrivingEventType type)
    {
        private bool _armed, _active;
        private TelemetrySample? _start, _peak;
        private double _initial, _maximum;

        public void Reset()
        {
            _armed = _active = false;
            _start = _peak = null;
        }

        public void Update(TelemetrySample sample, double value, List<DrivingEvent> events, double dt)
        {
            if (!double.IsFinite(value)) { Reset(); return; }
            if (value < low)
            {
                if (_active && type == DrivingEventType.BrakeStarted)
                {
                    events.Add(Create(_peak!, DrivingEventType.PeakBrake, _maximum, "Highest brake during application"));
                    events.Add(Create(sample, DrivingEventType.BrakeReleased, value, "Brake below 2%"));
                }
                Reset();
                _armed = true;
                return;
            }
            if (!_armed) return;
            if (_start is null)
            {
                if (value < high) return;
                _start = _peak = sample;
                _initial = _maximum = value;
            }
            if (value > _maximum) { _maximum = value; _peak = sample; }
            if (_active || (sample.SessionElapsedSeconds - _start.SessionElapsedSeconds < hold && dt < hold)) return;
            _active = true;
            events.Add(Create(_start, type, _initial, $"Threshold {high:P1} after < {low:P1}"));
        }
    }

    private static DrivingEvent Create(TelemetrySample sample, DrivingEventType type, double value, string evidence) =>
        new(1, type, sample.SessionElapsedSeconds, sample.LapDistanceMeters, sample.LapNumber, value, evidence);
}
