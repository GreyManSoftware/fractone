using System.Globalization;
using Fractal.Companion.Catalog;
using Fractal.Core;
using NWaves.Transforms;

namespace Fractal.Fm9
{
	// What an input change does to the amp, measured at the preset output and independent of level (trim changes loudness,
	// which levelling handles): Crest is the mean peak-to-RMS of the playing 50 ms frames, which clipping and compression
	// lower; Tilt is the slope of the average spectrum in third-octave bands from 40 Hz (bass presets too) to 5 kHz (above
	// it lossy stems and fizz are unreliable), in dB per octave.
	public sealed record Fm9InputDriveFeatures(double CrestDecibels, double TiltDecibelsPerOctave);

	// One re-amp probe of the input fit: the trim (dB from the starting trim) and shelf gain it played with, and its cost.
	public sealed record Fm9InputEqProbe(int Number, double TrimDecibels, double ShelfDecibels, double Cost,
		double CrestDecibels, double TiltDecibelsPerOctave);

	// The fit for one scene: what the Amp channel had and has now. Applied is false when nothing beat the start by enough,
	// in which case the start was put back.
	public sealed record Fm9InputEqResult(int Scene, string Amp, string Channel, bool Applied, double TrimBefore, double TrimAfter,
		string InputEqBefore, string InputEqAfter, Fm9InputDriveFeatures Target, IReadOnlyList<Fm9InputEqProbe> Probes,
		IReadOnlyList<string> Notes);

	public static class Fm9InputDrive
	{
		private const double FrameSeconds = 0.05, ActiveRangeDecibels = 30, LowHz = 40, HighHz = 5000;
		// A crest gap of half a dB costs as much as a tilt gap of half a dB per octave: a whole 6 dB of trim moves a driven
		// amp's crest by well under 1 dB, so crest needs the finer scale to steer the trim at all.
		private const double CrestScale = 0.5, TiltScale = 0.5;

		public static Fm9InputDriveFeatures Measure(MultichannelAudioBuffer audio)
		{
			ArgumentNullException.ThrowIfNull(audio);
			int length = audio.Channels[0].Count, rate = audio.SampleRate;
			float[] mono = new float[length];
			foreach (IReadOnlyList<float> channel in audio.Channels)
				for (int index = 0; index < length; index++) mono[index] += channel[index] / audio.Channels.Count;

			int hop = Math.Max(1, (int)(FrameSeconds * rate)), frames = length / hop;
			if (frames == 0) throw new ArgumentException("The recording is shorter than 50 ms.", nameof(audio));
			double[] rms = new double[frames], peak = new double[frames];
			for (int frame = 0; frame < frames; frame++)
			{
				double sum = 0, high = 0;
				for (int index = frame * hop; index < (frame + 1) * hop; index++)
				{
					sum += mono[index] * (double)mono[index];
					high = Math.Max(high, Math.Abs(mono[index]));
				}
				rms[frame] = Math.Sqrt(sum / hop);
				peak[frame] = high;
			}
			double loudest = rms.Max();
			if (loudest <= 1e-6) throw new InvalidOperationException("The recording is silent.");
			double floor = loudest * Math.Pow(10, -ActiveRangeDecibels / 20);
			double[] crests = Enumerable.Range(0, frames).Where(frame => rms[frame] >= floor && rms[frame] > 0)
				.Select(frame => 20 * Math.Log10(peak[frame] / rms[frame])).ToArray();
			return new(crests.Average(), Tilt(mono, rate));
		}

		public static double Cost(Fm9InputDriveFeatures take, Fm9InputDriveFeatures target) =>
			Math.Pow((take.CrestDecibels - target.CrestDecibels) / CrestScale, 2) +
			Math.Pow((take.TiltDecibelsPerOctave - target.TiltDecibelsPerOctave) / TiltScale, 2);

		// Average power spectrum (Hann, half overlap), third-octave band levels, least-squares slope against octaves.
		private static double Tilt(float[] mono, int rate)
		{
			int size = 1;
			while (size < 16_384 && size * 2 <= mono.Length) size *= 2;
			RealFft fft = new(size);
			float[] window = [.. Enumerable.Range(0, size).Select(index => (float)(0.5 - (0.5 * Math.Cos(2 * Math.PI * index / size))))];
			double[] power = new double[(size / 2) + 1];
			float[] block = new float[size], spectrum = new float[(size / 2) + 1];
			for (int start = 0; start + size <= mono.Length; start += size / 2)
			{
				for (int index = 0; index < size; index++) block[index] = mono[start + index] * window[index];
				fft.PowerSpectrum(block, spectrum, false);
				for (int bin = 0; bin < power.Length; bin++) power[bin] += spectrum[bin];
			}
			List<(double Octave, double Decibels)> bands = [];
			for (double centre = LowHz; centre <= HighHz; centre *= Math.Pow(2, 1.0 / 3))
			{
				int low = (int)Math.Ceiling(centre / Math.Pow(2, 1.0 / 6) * size / rate);
				int high = (int)Math.Floor(centre * Math.Pow(2, 1.0 / 6) * size / rate);
				double sum = 0;
				for (int bin = Math.Max(1, low); bin <= Math.Min(high, power.Length - 1); bin++) sum += power[bin];
				if (high >= low && sum > 0) bands.Add((Math.Log2(centre / LowHz), 10 * Math.Log10(sum / (high - low + 1))));
			}
			double meanX = bands.Average(band => band.Octave), meanY = bands.Average(band => band.Decibels);
			return bands.Sum(band => (band.Octave - meanX) * (band.Decibels - meanY)) / bands.Sum(band => Math.Pow(band.Octave - meanX, 2));
		}
	}

	// Coordinate search over the shelf gain (dB) then the input trim (dB): probe a step either side, fit a parabola through
	// the three costs, probe its minimum when it is new, keep the best. Every probe is a real re-amp, so the budget is hard.
	public static class Fm9InputEqSearch
	{
		public const double Step = 3, TrimRange = 6, ShelfRange = 6;
		// The best point must beat the start by this fraction of its cost and by this much outright (a quarter of a half-dB
		// crest or tilt step), or the start is kept: 4 s probes wobble, and a start already close needs no change.
		public const double RequiredImprovement = 0.1, MinimumImprovement = 0.25;

		public static async Task<(double Trim, double Shelf, IReadOnlyList<Fm9InputEqProbe> Probes, bool Improved)> RunAsync(
			double startShelf, bool fitShelf, int budget,
			Func<double, double, CancellationToken, Task<(double Cost, Fm9InputDriveFeatures Features)>> probe,
			CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(probe);
			if (budget < 1) throw new ArgumentOutOfRangeException(nameof(budget), "The fit needs at least one probe.");
			List<Fm9InputEqProbe> probes = [];
			Dictionary<(double, double), double> seen = [];

			async Task<double?> Try(double trim, double shelf)
			{
				(double, double) key = (Math.Round(trim, 1), Math.Round(shelf, 1));
				if (seen.TryGetValue(key, out double known)) return known;
				if (probes.Count >= budget) return null;
				(double cost, Fm9InputDriveFeatures features) = await probe(key.Item1, key.Item2, cancellationToken);
				probes.Add(new(probes.Count + 1, key.Item1, key.Item2, Math.Round(cost, 3), Math.Round(features.CrestDecibels, 2),
					Math.Round(features.TiltDecibelsPerOctave, 3)));
				seen[key] = cost;
				return cost;
			}

			double bestTrim = 0, bestShelf = Math.Clamp(startShelf, -ShelfRange, ShelfRange);
			double startCost = (await Try(bestTrim, bestShelf))!.Value, bestCost = startCost;
			// The shelf first: how bright the input is sets what clips, so the trim is judged with the right brightness.
			foreach (bool shelfAxis in fitShelf ? new[] { true, false } : [false])
			{
				double range = shelfAxis ? ShelfRange : TrimRange;
				double centre = shelfAxis ? bestShelf : bestTrim;
				List<(double Value, double Cost)> points = [(centre, bestCost)];
				foreach (double value in new[] { centre - Step, centre + Step }.Select(value => Math.Clamp(value, -range, range)).Distinct())
				{
					if (Math.Abs(value - centre) < 0.05) continue;
					if (await Try(shelfAxis ? bestTrim : value, shelfAxis ? value : bestShelf) is double cost) points.Add((value, cost));
				}
				if (points.Count == 3 && Vertex(points) is double vertex)
				{
					vertex = Math.Clamp(vertex, Math.Max(-range, centre - (1.5 * Step)), Math.Min(range, centre + (1.5 * Step)));
					if (points.All(point => Math.Abs(point.Value - vertex) > 0.5) &&
						await Try(shelfAxis ? bestTrim : vertex, shelfAxis ? vertex : bestShelf) is double cost)
						points.Add((Math.Round(vertex, 1), cost));
				}
				(double Value, double Cost) best = points.MinBy(point => point.Cost);
				bestCost = best.Cost;
				if (shelfAxis) bestShelf = best.Value;
				else bestTrim = best.Value;
			}
			bool improved = bestCost < startCost * (1 - RequiredImprovement) && startCost - bestCost >= MinimumImprovement;
			return improved ? (bestTrim, bestShelf, probes, true) : (0, Math.Clamp(startShelf, -ShelfRange, ShelfRange), probes, false);
		}

		// The minimum of the parabola through three points, or null when they don't curve upwards.
		internal static double? Vertex(IReadOnlyList<(double Value, double Cost)> points)
		{
			(double x1, double y1) = points[0];
			(double x2, double y2) = points[1];
			(double x3, double y3) = points[2];
			double denominator = (x1 - x2) * (x1 - x3) * (x2 - x3);
			if (Math.Abs(denominator) < 1e-12) return null;
			double a = ((x3 * (y2 - y1)) + (x2 * (y1 - y3)) + (x1 * (y3 - y2))) / denominator;
			double b = ((x3 * x3 * (y1 - y2)) + (x2 * x2 * (y3 - y1)) + (x1 * x1 * (y2 - y3))) / denominator;
			return a > 1e-9 ? -b / (2 * a) : null;
		}
	}

	// The Amp's input settings by dictionary id (the FracTone names are generic: "Type", "Gain 2").
	internal static class Fm9AmpInput
	{
		public const string Trim = "Input Trim";
		public const int TypeId = 108, FrequencyId = 78, QId = 77, GainId = 79;
		public const string HighShelf = "2", Peaking = "1";
		public const double DefaultShelfHz = 800, ShelfQ = 0.707;

		public static string Name(int id) => Fm9BlockSettings.For("Amp").FirstOrDefault(setting => setting.Id == id)?.Name
			?? throw new NotSupportedException($"The Amp's Input EQ setting {id} is not in this dictionary.");

		public static string Describe(IReadOnlyDictionary<string, string> settings)
		{
			string type = settings.GetValueOrDefault(Name(TypeId)) switch { "0" => "low shelf", "1" => "peaking", "2" => "high shelf", "3" => "tilt", var other => other ?? "?" };
			return $"{type} {settings.GetValueOrDefault(Name(FrequencyId))} Hz, Q {settings.GetValueOrDefault(Name(QId))}, {settings.GetValueOrDefault(Name(GainId))} dB";
		}

		public static double Number(IReadOnlyDictionary<string, string> settings, string name) =>
			double.Parse(settings[name], CultureInfo.InvariantCulture);

		public static string Text(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
	}
}
