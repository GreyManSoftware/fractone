using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fractal.Application
{
	// The instrument a preset is for. Guitar is the default (0), so contexts and requests saved before bass presets read as
	// Guitar and, with WhenWritingDefault, a guitar job still serialises exactly as it did; older builds ignore "Bass".
	[JsonConverter(typeof(JsonStringEnumConverter<ToneDesignInstrument>))]
	public enum ToneDesignInstrument
	{
		Guitar = 0,
		Bass = 1
	}

	public sealed record PickupOption(string Value, string Label);

	public static class ToneDesignInstruments
	{
		public const string Guitar = nameof(ToneDesignInstrument.Guitar);
		public const string Bass = nameof(ToneDesignInstrument.Bass);

		public static IReadOnlyList<string> Names { get; } = [Guitar, Bass];

		public static IReadOnlyList<string> GuitarPickups { get; } =
		[
			"Active humbuckers",
			"Passive humbuckers",
			"Single coils",
			"P90s",
			"Other / mixed"
		];

		public static IReadOnlyList<string> BassPickups { get; } =
		[
			"Passive single-coil (J-style)",
			"Passive split-coil (P-style)",
			"Humbucker (MM-style)",
			"Active",
			"Other / mixed"
		];

		// For the page: instrument name -> its pickup choices (the value posted is the label itself).
		public static IReadOnlyDictionary<string, IReadOnlyList<PickupOption>> PickupOptions { get; } =
			new Dictionary<string, IReadOnlyList<PickupOption>>(StringComparer.Ordinal)
			{
				[Guitar] = GuitarPickups.Select(pickup => new PickupOption(pickup, pickup)).ToArray(),
				[Bass] = BassPickups.Select(pickup => new PickupOption(pickup, pickup)).ToArray()
			};

		public static IReadOnlyList<string> PickupsFor(ToneDesignInstrument instrument) =>
			instrument == ToneDesignInstrument.Bass ? BassPickups : GuitarPickups;

		public static bool IsListedPickup(ToneDesignInstrument instrument, string? pickup) =>
			pickup is not null && PickupsFor(instrument).Contains(pickup, StringComparer.Ordinal);

		// Exact names only ("Guitar" or "Bass"); a missing value is the default Guitar, anything else is refused.
		public static bool TryParse(string? text, out ToneDesignInstrument instrument)
		{
			instrument = ToneDesignInstrument.Guitar;
			if (string.IsNullOrEmpty(text) || text == Guitar)
				return true;
			if (text == Bass)
			{
				instrument = ToneDesignInstrument.Bass;
				return true;
			}
			return false;
		}

		public static string Name(ToneDesignInstrument instrument) =>
			instrument == ToneDesignInstrument.Bass ? Bass : Guitar;

		// How prompts and job pages describe it.
		public static string Describe(ToneDesignInstrument instrument) =>
			instrument == ToneDesignInstrument.Bass ? "Bass guitar" : "Guitar";
	}

	public sealed record Fm9BassModel(string Name, string Models, string Source);

	public sealed record Fm9BassCab(string Name, int Bank, string Family, string Models, string Source);

	// The FM9 firmware-12 hardware made for bass (catalogue fm9-12-bass-roster.json, from the Fractal Audio wiki): what a
	// bass preset reaches for first, and what makes a guitar amp or cab on a bass preset worth a caution.
	public static class Fm9BassRoster
	{
		private static readonly Lazy<Roster> Loaded = new(Load);

		public static IReadOnlyList<Fm9BassModel> Amps => Loaded.Value.Amps;
		public static IReadOnlyList<Fm9BassModel> Drives => Loaded.Value.Drives;
		public static IReadOnlyList<Fm9BassCab> Cabs => Loaded.Value.Cabs;
		public static IReadOnlyList<Fm9BassModel> DynaCabs => Loaded.Value.DynaCabs;
		public static IReadOnlyList<(string Block, string Use)> Effects => Loaded.Value.Effects;

		public static bool IsBassAmp(string? name) =>
			name is not null && Amps.Any(amp => amp.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

		// A cab of a bass family, in any bank or mic (the families are the cabinets, the menu shows one entry each).
		public static bool IsBassCab(string? name) =>
			name is not null && Cabs.Any(cab => name.StartsWith(cab.Family + " ", StringComparison.OrdinalIgnoreCase) ||
				name.Equals(cab.Family, StringComparison.OrdinalIgnoreCase) || name.Equals(cab.Name, StringComparison.OrdinalIgnoreCase));

		public static bool IsBassDynaCab(string? name) =>
			name is not null && DynaCabs.Any(cab => cab.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

		private sealed record Roster(IReadOnlyList<Fm9BassModel> Amps, IReadOnlyList<Fm9BassModel> Drives,
			IReadOnlyList<Fm9BassCab> Cabs, IReadOnlyList<Fm9BassModel> DynaCabs, IReadOnlyList<(string, string)> Effects);

		private static Roster Load()
		{
			using Stream stream = typeof(Fm9BassRoster).Assembly.GetManifestResourceStream("Fractal.Application.fm9-bass-roster.json")
				?? throw new InvalidOperationException("The bass roster is missing from this build.");
			using JsonDocument document = JsonDocument.Parse(stream);
			JsonElement root = document.RootElement;
			JsonElement sources = root.GetProperty("sources");
			string Source(JsonElement entry) => sources.GetProperty(entry.GetProperty("source").GetString()!).GetString()!;
			Fm9BassModel[] Models(string property) => root.GetProperty(property).EnumerateArray()
				.Select(entry => new Fm9BassModel(entry.GetProperty("name").GetString()!, entry.GetProperty("models").GetString()!, Source(entry)))
				.ToArray();
			return new(Models("amps"), Models("drives"),
				root.GetProperty("cabs").EnumerateArray().Select(entry => new Fm9BassCab(
					entry.GetProperty("name").GetString()!,
					entry.GetProperty("bank").GetInt32(),
					entry.GetProperty("family").GetString()!,
					entry.GetProperty("models").GetString()!,
					Source(entry))).ToArray(),
				Models("dynaCabs"),
				root.GetProperty("effects").EnumerateArray().Select(entry =>
					(entry.GetProperty("block").GetString()!, entry.GetProperty("use").GetString()!)).ToArray());
		}

		// The system-prompt section for a bass preset. Guitar presets never see it, so their prompt is unchanged.
		public static string DescribeForPrompt()
		{
			string amps = string.Join("; ", Amps.Select(amp => $"{amp.Name} ({amp.Models})"));
			string drives = string.Join("; ", Drives.Take(5).Select(drive => $"{drive.Name} ({drive.Models})"));
			string cabs = string.Join("; ", Cabs.Select(cab => $"{cab.Name} ({cab.Models})"));
			string dynaCabs = string.Join("; ", DynaCabs.Select(cab => $"{cab.Name} ({cab.Models})"));
			string effects = string.Join("; ", Effects.Select(effect => $"{effect.Block}: {effect.Use}"));
			return string.Create(CultureInfo.InvariantCulture, $"""
				Instrument: this preset is for BASS GUITAR. Where the rules above say guitar, read bass; the bass rules here take precedence.
				Bass amps on the FM9 (name = hardware): {amps}. Prefer these for a bass rig: the SVT for most rock and metal bass, the Portaflex for vintage studio bass, the MESA Bass 400 and Orange AD200 where the bassist used them. Many bassists recorded through guitar amps or DI only: when the bassist really used a guitar amp (a Marshall, a Hiwatt), choose it as the hardware actually used; when the bass went straight to the desk, use a DI drive (below) into a clean bass amp at low gain, or say so in the rationale.
				Bass drives and DIs (name = hardware): {drives}. A DI or preamp pedal with its own Blend, a bass fuzz or a bass distortion is usually blended with the clean bass to keep the low end: a Drive Mix below 100 is right for bass when the rationale names it a blend.
				Bass cabs: choose one of these exactly as written (they are factory cabs with their banks), unless the bassist used a guitar cab: {cabs}.
				Bass DynaCabs, when DynaCab is allowed: {dynaCabs}.
				Bass gain staging: most bass tones are clean or lightly driven; keep Amp Gain moderate unless the recording is overdriven, keep Bass on the amp moderate (the speaker and cab already supply low end) and set Master for power-amp warmth. The fundamental lives at 40-100 Hz: keep the Cab Low Cut at 20-40 Hz and the Amp Low Cut at or below 40 Hz, never the guitar 80 Hz cut; the Gate, if used, lets notes ring (gentle Threshold, slow Release) and its Low Cut stays at its lowest. High Cut on the Cab around 4-6 kHz suits most bass cabs without a tweeter; keep it higher for a tweeter cab, slap or a modern bright tone. Reverb is usually off or very low on bass.
				Common bass effects: {effects}.
				""");
		}
	}
}
