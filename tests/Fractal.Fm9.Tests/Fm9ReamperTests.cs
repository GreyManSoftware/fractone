using Fractal.Companion.Protocol;
using Fractal.Core;

namespace Fractal.Fm9.Tests
{
	public sealed class Fm9ReamperTests : IDisposable
	{
		private const int Rate = 44_100;
		private readonly TemporaryFolder _folder = new();
		private readonly List<int> _scenesPlayed = [];
		private FakeFm9 _fm9 = null!;

		public void Dispose() => _folder.Dispose();

		private Fm9Live _live = null!;

		// drivenAmp: a fake amp with the FM9's input stage: Input Trim, the Input EQ high shelf, then a soft clip and a darker
		// "cab", so input changes alter crest and tilt nonlinearly, as a real preamp does.
		private Fm9Reamper Reamper(string fixture, bool drivenAmp = false)
		{
			Fm9PresetDump preset = Fm9PresetDump.Parse(File.ReadAllBytes(Fixtures.Path(fixture)));
			_fm9 = new(preset) { EditBuffer = preset, Preset = 505 };
			_fm9.Slots[505] = preset;
			Fm9Connection connection = new(() => _fm9, _folder.File("midi.lock"));
			Fm9Live live = _live = new(connection, _folder.File("state")) { Wait = (_, _) => Task.CompletedTask };
			Fm9Device device = new(connection, new Fm9Settings { WorkFolder = _folder.Root }) { Wait = (_, _) => Task.CompletedTask };
			// The amp: darker and quieter than the DI, then the Output block's master and scene trim, as on the FM9.
			// Records which scene was playing.
			return new(live, device, async (dry, rate, options, token) =>
			{
				int scene = _fm9.Scene;
				_scenesPlayed.Add(scene);
				if (drivenAmp)
				{
					IReadOnlyDictionary<string, string> amp = (await live.GetAsync(new("Amp", 1), null, null, token)).Settings;
					double Number(string name) => double.Parse(amp[name], System.Globalization.CultureInfo.InvariantCulture);
					return new MultichannelAudioBuffer(rate, DrivenAmp(dry, rate, Number("Input Trim"),
						amp["Type"] == "2" ? Number("Gain 2") : 0, (int)(options.TailSeconds * rate)));
				}
				Fm9LiveBlockState output = await live.GetAsync(new("Output", 1), null, ["Level", $"Scene {scene} Level"], token);
				double decibels = output.Settings.Values.Sum(value => double.Parse(value, System.Globalization.CultureInfo.InvariantCulture));
				float gain = (float)Math.Pow(10, decibels / 20);
				int total = dry[0].Length + (int)(options.TailSeconds * rate);
				float[][] wet = dry.Select(channel =>
				{
					float[] output = new float[total];
					float state = 0;
					for (int index = 0; index < channel.Length; index++) output[index] = gain * (state += 0.2f * ((channel[index] * 0.5f) - state));
					return output;
				}).ToArray();
				return new MultichannelAudioBuffer(rate, wet);
			}) { Wait = (_, _) => Task.CompletedTask };
		}

		private static float[][] DrivenAmp(float[][] dry, int rate, double trim, double shelfDecibels, int tail)
		{
			MultichannelAudioBuffer input = new(rate, dry.Select(channel => channel.Select(sample => (float)(sample * trim)).ToArray()).ToArray());
			if (shelfDecibels != 0) input = ParametricEqResponse.Apply(input, [new(ParametricEqShape.HighShelf, 800, 0.707, shelfDecibels)]);
			return input.Channels.Select(channel =>
			{
				float[] output = new float[channel.Count + tail];
				float state = 0;
				for (int index = 0; index < channel.Count; index++)
					output[index] = state += 0.3f * ((float)Math.Tanh(4 * channel[index]) * 0.5f - state);
				return output;
			}).ToArray();
		}

		// Plucked notes: decaying bursts of darkened noise every half second, so frames have attacks to clip.
		private string GuitarDi(double seconds)
		{
			Random random = new(5);
			float[] samples = new float[(int)(seconds * Rate)];
			float state = 0;
			for (int index = 0; index < samples.Length; index++)
			{
				double sinceNote = index % (Rate / 2) / (double)Rate;
				state += 0.25f * ((float)((random.NextDouble() * 2) - 1) - state);
				samples[index] = (float)(state * 0.6 * Math.Exp(-sinceNote * 5));
			}
			string path = _folder.File("guitar di.wav");
			using FileStream stream = File.Create(path);
			WaveFileWriter.WritePcm24(new MultichannelAudioBuffer(Rate, [samples]), stream);
			return path;
		}

		private string Stem(string di, double trimDecibels, double shelfDecibels)
		{
			float[] dry = [.. AudioFiles.Read(di).Channels[0]];
			string path = _folder.File("stem.wav");
			using FileStream stream = File.Create(path);
			WaveFileWriter.WritePcm24(new MultichannelAudioBuffer(Rate, DrivenAmp([dry], Rate, Math.Pow(10, trimDecibels / 20), shelfDecibels, 0)), stream);
			return path;
		}

		[DictionaryTheory]
		// The artist hit the amp harder and darker than this player's guitar does, then softer and brighter, then the same.
		[InlineData(5, -4, true)]
		[InlineData(-5, 4, true)]
		[InlineData(0, 0, true)]
		// Match with a stem alone does not fit the input: it is opt-in.
		[InlineData(5, -4, false)]
		public async Task TheInputFitMovesTrimAndShelfTowardsTheTargetWithinItsProbeBudget(double trimDecibels, double shelfDecibels, bool optIn)
		{
			Fm9Reamper reamper = Reamper("fm9-uploaded-usb-input.syx", drivenAmp: true);
			// Scene 2 gets an Amp channel of its own, so the fit may change it.
			await _live.SelectSceneAsync(2, CancellationToken.None);
			await _live.SetBlockAsync(new("Amp", 1), "B", null, CancellationToken.None);
			string di = GuitarDi(5);

			Fm9ReampResult result = await reamper.RunAsync(di, [2], _folder.File("reamp"),
				new Fm9ReampOptions { Stem = Stem(di, trimDecibels, shelfDecibels), Match = true, InputEq = optIn ? true : null }, CancellationToken.None);

			if (!optIn)
			{
				Assert.Null(result.InputEq);
				Assert.DoesNotContain(_fm9.ParameterChanges, change => change.Effect == 58);
				return;
			}

			Fm9InputEqResult fit = Assert.Single(result.InputEq!);
			Assert.Equal("B", fit.Channel);
			Assert.InRange(fit.Probes.Count, 4, 8);
			if (trimDecibels == 0)
			{
				// Already there: the start goes back exactly, flat peaking Input EQ included.
				Assert.False(fit.Applied, string.Join(" | ", fit.Probes));
				Assert.Equal(fit.InputEqBefore, fit.InputEqAfter);
				Assert.Equal(fit.TrimBefore, fit.TrimAfter);
				return;
			}
			Assert.True(fit.Applied, string.Join(" ", fit.Notes));
			double trimChange = 20 * Math.Log10(fit.TrimAfter / fit.TrimBefore);
			Assert.True(Math.Sign(trimChange) == Math.Sign(trimDecibels) && Math.Abs(trimChange) > 2, $"trim {fit.TrimBefore} -> {fit.TrimAfter}; target {fit.Target}; " + string.Join(" | ", fit.Probes));
			Assert.StartsWith("high shelf 800 Hz", fit.InputEqAfter);
			Fm9InputEqProbe best = fit.Probes.MinBy(probe => probe.Cost)!;
			Assert.True(Math.Sign(best.ShelfDecibels) == Math.Sign(shelfDecibels), $"shelf {best.ShelfDecibels}");
			Assert.True(best.Cost < fit.Probes[0].Cost / 2, $"cost {fit.Probes[0].Cost} -> {best.Cost}");
			IReadOnlyDictionary<string, string> live = (await _live.GetAsync(new("Amp", 1), "B", ["Input Trim"], CancellationToken.None)).Settings;
			Assert.Equal(fit.TrimAfter, double.Parse(live["Input Trim"], System.Globalization.CultureInfo.InvariantCulture));
		}

		[DictionaryFact]
		public async Task AnAmpChannelOtherScenesPlayIsLeftAlone()
		{
			Fm9Reamper reamper = Reamper("fm9-uploaded-usb-input.syx", drivenAmp: true);
			string di = GuitarDi(3);

			Fm9ReampResult result = await reamper.RunAsync(di, [1], _folder.File("reamp"),
				new Fm9ReampOptions { Stem = Stem(di, 5, -4), Match = true, InputEq = true }, CancellationToken.None);

			Assert.Empty(result.InputEq!);
			Assert.Contains(result.Notes, note => note.Contains("also plays in scenes", StringComparison.Ordinal));
			Assert.DoesNotContain(_fm9.ParameterChanges, change => change.Effect == 58);
		}

		[Theory]
		[InlineData(8, 4, -2)]
		[InlineData(3, 4, -2)]
		[InlineData(1, 0, 0)]
		public async Task TheSearchStaysWithinItsBudgetAndHeadsForTheMinimum(int budget, double trimMinimum, double shelfMinimum)
		{
			int calls = 0;
			(double trim, double shelf, IReadOnlyList<Fm9InputEqProbe> probes, _) = await Fm9InputEqSearch.RunAsync(0, true, budget,
				(trim, shelf, _) =>
				{
					calls++;
					double cost = 1 + Math.Pow(trim - trimMinimum, 2) + Math.Pow(shelf - shelfMinimum, 2);
					return Task.FromResult((cost, new Fm9InputDriveFeatures(0, 0)));
				}, CancellationToken.None);

			Assert.Equal(calls, probes.Count);
			Assert.InRange(calls, 1, budget);
			if (budget >= 7)
			{
				Assert.Equal(trimMinimum, trim, 0.5);
				Assert.Equal(shelfMinimum, shelf, 0.5);
			}
			else if (budget > 1)
				Assert.True(shelf < 0 && trim == 0, $"trim {trim}, shelf {shelf}");
		}

		[Fact]
		public void ClippingLowersCrestAndAHighShelfRaisesTilt()
		{
			Random random = new(7);
			float[] noise = [.. Enumerable.Range(0, Rate * 2).Select(_ => (float)((random.NextDouble() * 2) - 1) * 0.2f)];
			MultichannelAudioBuffer clean = new(Rate, [noise]);
			Fm9InputDriveFeatures plain = Fm9InputDrive.Measure(clean);

			Fm9InputDriveFeatures clipped = Fm9InputDrive.Measure(new(Rate, [[.. noise.Select(sample => (float)Math.Tanh(10 * sample))]]));
			Fm9InputDriveFeatures brighter = Fm9InputDrive.Measure(ParametricEqResponse.Apply(clean, [new(ParametricEqShape.HighShelf, 800, 0.707, 6)]));

			Assert.True(clipped.CrestDecibels < plain.CrestDecibels - 2, $"crest {plain.CrestDecibels} -> {clipped.CrestDecibels}");
			Assert.True(brighter.TiltDecibelsPerOctave > plain.TiltDecibelsPerOctave + 0.5, $"tilt {plain.TiltDecibelsPerOctave} -> {brighter.TiltDecibelsPerOctave}");
			Assert.Equal(plain.CrestDecibels, Fm9InputDrive.Measure(new(Rate, [[.. noise.Select(sample => sample * 0.25f)]])).CrestDecibels, 0.01);
		}

		private string Di(double silenceSeconds, double playingSeconds)
		{
			Random random = new(3);
			float[] samples = [.. new float[(int)(silenceSeconds * Rate)],
				.. Enumerable.Range(0, (int)(playingSeconds * Rate)).Select(_ => (float)((random.NextDouble() * 2) - 1) * 0.3f)];
			string path = _folder.File("di.wav");
			using FileStream stream = File.Create(path);
			WaveFileWriter.WritePcm24(new MultichannelAudioBuffer(Rate, [samples]), stream);
			return path;
		}

		[DictionaryFact]
		public async Task EachSceneIsSelectedThenRecordedAndMeasured()
		{
			Fm9Reamper reamper = Reamper("fm9-uploaded-usb-input.syx");

			Fm9ReampResult result = await reamper.RunAsync(Di(1, 6), [1, 3], _folder.File("reamp"), new Fm9ReampOptions(), CancellationToken.None);

			Assert.Equal([1, 3], _scenesPlayed);
			Assert.Equal([1, 3], result.Takes.Select(take => take.Scene));
			Assert.All(result.Takes, take => Assert.True(File.Exists(take.File)));
			Assert.InRange(result.TrimmedSeconds, 0.9, 1.0);
			Assert.All(result.Takes, take => Assert.InRange(take.Measurement!.ActiveSeconds, 5.5, 6.5));
			Assert.All(result.Takes, take => Assert.Equal(take.Measurement!.IntegratedLufs, take.Level!.Lufs));
		}

		[DictionaryFact]
		public async Task WithAStemEachSceneGetsItsOwnFittedEqChannel()
		{
			Fm9Reamper reamper = Reamper("fm9-uploaded-usb-input.syx");
			// The target is the bright DI itself, so each darkened take needs its top end back.
			string di = Di(0, 6);

			Fm9ReampResult result = await reamper.RunAsync(di, [1, 2], _folder.File("reamp"),
				new Fm9ReampOptions { Stem = di, Match = true }, CancellationToken.None);

			Assert.True(result.Matched is not null, string.Join(" ", result.Notes));
			Assert.All(result.Takes, take => Assert.NotNull(take.Comparison));
			Fm9PresetSummary matched = Fm9Presets.Describe(result.Matched!.Output);
			string first = matched.Scenes[0].Blocks.Single(block => block.Block == "Parametric EQ 1").Channel;
			string second = matched.Scenes[1].Blocks.Single(block => block.Block == "Parametric EQ 1").Channel;
			Assert.NotEqual(first, second);
		}

		[DictionaryFact]
		public async Task LevellingSetsThePresetSoItsLoudestScenePeaksAtTheTarget()
		{
			Fm9Reamper reamper = Reamper("fm9-uploaded-usb-input.syx");
			Fm9Live live = new(new Fm9Connection(() => _fm9, _folder.File("midi2.lock")), _folder.File("state2")) { Wait = (_, _) => Task.CompletedTask };
			double before = double.Parse((await live.GetAsync(new("Output", 1), null, ["Level"], CancellationToken.None)).Settings["Level"],
				System.Globalization.CultureInfo.InvariantCulture);

			Fm9ReampResult result = await reamper.RunAsync(Di(0, 4), [1, 2, 3, 4, 5, 6, 7, 8], _folder.File("reamp"),
				new Fm9ReampOptions { Level = true }, CancellationToken.None);

			Assert.Equal(Fm9PresetLevelling.DefaultPeakTarget, result.Levelling!.PredictedLoudestPeak);
			double after = double.Parse((await live.GetAsync(new("Output", 1), null, ["Level"], CancellationToken.None)).Settings["Level"],
				System.Globalization.CultureInfo.InvariantCulture);
			Assert.Equal(before + result.Levelling.MasterChange, after, 0.15);
			Assert.NotEmpty(result.Probes!);
			Assert.Equal(8, result.Takes.Count);
			Assert.Equal(1, _fm9.Scene);
		}

		[DictionaryFact]
		public async Task APresetWithoutTheUsbInputIsRefusedBeforeAnythingPlays()
		{
			Fm9Reamper reamper = Reamper("metallica-eight-scenes.syx");

			await Assert.ThrowsAsync<InvalidOperationException>(() =>
				reamper.RunAsync(Di(0, 3), [1], _folder.File("reamp"), new Fm9ReampOptions(), CancellationToken.None));

			Assert.Empty(_scenesPlayed);
		}

		[Fact]
		public void ADiIsResampledToTheDeviceRateKeepingItsLength()
		{
			float[] samples = [.. Enumerable.Range(0, Rate).Select(index => (float)Math.Sin(2 * Math.PI * 440 * index / Rate))];

			float[][] resampled = Fm9Reamper.Resample([samples], Rate, 48_000);

			Assert.InRange(resampled[0].Length, 47_990, 48_010);
			Assert.InRange(resampled[0].Skip(1000).Take(46_000).Max(), 0.95f, 1.05f);
		}

		[Fact]
		public void TheFirstNoteIsFoundWithAShortLeadIn()
		{
			float[] samples = [.. new float[Rate * 2], .. Enumerable.Repeat(0.5f, Rate)];

			Assert.Equal((Rate * 2) - (Rate / 20), Fm9Reamper.FirstNote([samples, samples], Rate));
		}
	}
}
