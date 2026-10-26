using System.Globalization;
using Fractal.Application;

namespace Fractal.Ai
{
	// Many bassists recorded through guitar amps and cabs, and the preset should use the hardware actually used, so a guitar
	// amp or cab on a bass preset is never corrected: the player is told, in one caution, to keep it only if that is so.
	public static class ToneDesignBassChecks
	{
		public static string? GuitarGearCaution(ToneDesignProposal proposal)
		{
			ArgumentNullException.ThrowIfNull(proposal);
			List<string> guitarGear = [];
			foreach (ToneDesignBlockProposal block in proposal.Blocks.Where(block => !ToneDesignEffects.IsEffect(block)))
			{
				foreach (string channel in block.GetAuthoredChannels())
				{
					IReadOnlyDictionary<string, string> parameters = block.GetParameters(channel);
					string? name = block.BlockType switch
					{
						"Amp" => Selected(parameters, "Amp Model", null) is { } amp && !Fm9BassRoster.IsBassAmp(amp.Name) ? amp.Name : null,
						"Cab" when !ToneDesignDynaCab.IsDynaCab(parameters) =>
							Selected(parameters, "Cab Type", Bank(parameters)) is { } cab && !Fm9BassRoster.IsBassCab(cab.Name) ? cab.Name : null,
						_ => null
					};
					if (name is not null && !guitarGear.Contains(name, StringComparer.Ordinal))
						guitarGear.Add(name);
				}
			}
			if (guitarGear.Count == 0)
				return null;
			string listed = string.Join(", ", guitarGear.Take(3));
			return $"This bass preset plays guitar gear ({listed}): keep it only if the bassist really used it for this recording; otherwise ask for a bass amp or cab such as the SV Bass 2 and 8x10 SV BASS.";
		}

		private static int? Bank(IReadOnlyDictionary<string, string> parameters) =>
			parameters.TryGetValue("Bank", out string? text) && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int bank)
				? bank : null;

		private static Fm9QualifiedModelChoice? Selected(IReadOnlyDictionary<string, string> parameters, string selector, int? bank)
		{
			if (!parameters.TryGetValue(selector, out string? text) ||
				!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int ordinal))
				return null;
			return Fm9QualifiedModelCatalog.Find(selector == "Amp Model" ? "Amp" : "Cab", ordinal, bank);
		}
	}
}
