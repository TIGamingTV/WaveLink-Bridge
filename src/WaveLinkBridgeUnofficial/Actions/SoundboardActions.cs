using MacroDeck.Localization;
using MacroDeck.Sdk;
using MacroDeck.Sdk.Actions;
using Serilog;
using WaveLinkBridgeUnofficial.WaveLink;

namespace WaveLinkBridgeUnofficial.Actions;

/// <summary>Plays a Wave Link Soundboard sound, or a random one out of a category ("Shuffle") - the
/// same two modes as Elgato's Stream Deck Soundboard action. What a press does to a sound that is
/// already playing (stop, restart, overlap, loop) is the sound's playback mode in Wave Link.</summary>
internal sealed class PlaySoundAction(WaveLinkClient client, ILogger logger)
	: WaveLinkActionBase(client, logger), IActionDefinition, IDynamicOptionsActionDefinition, IStateProviderActionDefinition
{
	public const string ActionId = "play-sound";

	public const string PlayingStateId = "playing";

	public const string StoppedStateId = "stopped";

	public string Id => ActionId;

	public LocalizedText Name => Strings.Actions.PlaySound.Name();

	public LocalizedText Description => Strings.Actions.PlaySound.Description();

	public IReadOnlyList<ActionParameter> Parameters { get; } =
	[
		ActionParameter.Choice(SoundModeParameter, SoundModeOptions(),
			label: Strings.Fields.SoundMode.Label(),
			description: Strings.Fields.SoundMode.Description(),
			defaultValue: PlayMode,
			required: true),
		Dynamic(SoundParameter, Strings.Fields.Sound.Label(), Strings.Fields.Sound.Description(), required: false),
		Dynamic(SoundCategoryParameter, Strings.Fields.SoundCategory.Label(), Strings.Fields.SoundCategory.Description(), required: false),
	];

	public MacroDeckPlatform Platforms => MacroDeckPlatform.All;

	public TimeSpan StatePollInterval => TimeSpan.FromSeconds(1);

	public IActionExecutor CreateExecutor() => new Executor(Client, Logger);

	/// <summary>Playing vs stopped for a "Play" button, from cache only: never connects, never throws.
	/// Null for shuffle buttons (no single sound to follow) and for sounds never seen.</summary>
	public Task<ActionStateSnapshot?> GetActionStateAsync(IReadOnlyDictionary<string, object?> parameters, CancellationToken cancellationToken)
	{
		try
		{
			if (IsShuffle(parameters.GetValueOrDefault(SoundModeParameter)) || parameters.GetValueOrDefault(SoundParameter) is not string { Length: > 0 } sound)
			{
				return Task.FromResult<ActionStateSnapshot?>(null);
			}

			bool? playing = Client.TryGetSoundPlaying(sound);
			if (playing is null && Client.ReadSoundboard().Supported is null)
			{
				return Task.FromResult<ActionStateSnapshot?>(null);
			}

			string active = playing switch
			{
				true => PlayingStateId,
				false => StoppedStateId,
				null => WaveLinkClient.UnavailableStateId,
			};
			return Task.FromResult<ActionStateSnapshot?>(new ActionStateSnapshot(PlayStates(), active));
		}
		catch
		{
			return Task.FromResult<ActionStateSnapshot?>(null);
		}
	}

	public async Task<DynamicOptionsResult> GetDynamicOptionsAsync(DynamicOptionsContext context, CancellationToken cancellationToken)
	{
		SoundboardState board;
		try
		{
			board = await Client.GetSoundboardAsync(cancellationToken).ConfigureAwait(false);
		}
		catch (WaveLinkNotConnectedException)
		{
			return OptionsError(Strings.Errors.WaveLinkNotRunning());
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			Logger.Debug(ex, "Soundboard options could not be loaded.");
			return OptionsError(Strings.Errors.OptionsFailed());
		}

		if (board.Supported == false)
		{
			return OptionsError(Strings.Errors.SoundboardUnsupported());
		}

		return context.ParameterName switch
		{
			SoundParameter => Options(SoundOptions(board)),
			SoundCategoryParameter => Options(CategoryOptions(board)),
			_ => OptionsError(Strings.Errors.UnknownParameter(context.ParameterName)),
		};
	}

	private static IReadOnlyList<ActionParameterOption> SoundOptions(SoundboardState board) =>
		[.. board.Sounds.Select(s => new ActionParameterOption
		{
			Value = s.Id,
			Label = board.Categories.FirstOrDefault(c => c.Id == s.CategoryId) is { } category
				? s.Name + " (" + category.Name + ")"
				: s.Name,
		})];

	private static List<ActionParameterOption> CategoryOptions(SoundboardState board)
	{
		var options = new List<ActionParameterOption>
		{
			new() { Value = WaveLinkClient.AllSoundsCategory, Label = Strings.Fields.SoundCategory.All() },
		};

		// Same rule as Elgato's plugin: "uncategorized" only means something once a category exists.
		if (board.Categories.Count > 0)
		{
			options.Add(new ActionParameterOption { Value = WaveLinkClient.UncategorizedCategory, Label = Strings.Fields.SoundCategory.Uncategorized() });
		}

		options.AddRange(board.Categories.Select(c => new ActionParameterOption { Value = c.Id, Label = c.Name }));
		return options;
	}

	private static IReadOnlyList<ActionParameterOption> SoundModeOptions() =>
	[
		new() { Value = PlayMode, Label = Strings.Fields.SoundMode.Play() },
		new() { Value = ShuffleMode, Label = Strings.Fields.SoundMode.Shuffle() },
	];

	/// <summary>Labels come from <see cref="MacroDeckStrings.States"/>, like the mute trio.</summary>
	private static IReadOnlyList<ActionStateDefinition> PlayStates() =>
	[
		new ActionStateDefinition(PlayingStateId, MacroDeckStrings.States.Active()),
		new ActionStateDefinition(StoppedStateId, MacroDeckStrings.States.Inactive()),
		new ActionStateDefinition(WaveLinkClient.UnavailableStateId, MacroDeckStrings.States.Unavailable()),
	];

	private static bool IsShuffle(object? soundMode) =>
		string.Equals(soundMode as string, ShuffleMode, StringComparison.OrdinalIgnoreCase);

	private sealed class Executor(WaveLinkClient client, ILogger logger) : WaveLinkActionBase(client, logger), IActionExecutor
	{
		public async Task<ActionResult> ExecuteAsync(ActionExecutionContext context)
		{
			try
			{
				if (IsShuffle(context.Parameters.GetValueOrDefault(SoundModeParameter)))
				{
					string category = context.Parameters.GetValueOrDefault(SoundCategoryParameter) is string { Length: > 0 } c
						? c
						: WaveLinkClient.AllSoundsCategory;
					await Client.TriggerRandomSoundAsync(category, context.CancellationToken).ConfigureAwait(false);
					return ActionResult.Success();
				}

				if (context.Parameters.GetValueOrDefault(SoundParameter) is not string { Length: > 0 } sound)
				{
					return ActionResult.Failed(ActionErrorCodes.InvalidParameter,
						MacroDeckStrings.Validation.Required(Strings.Fields.Sound.Label()));
				}

				await Client.TriggerSoundAsync(sound, context.CancellationToken).ConfigureAwait(false);
				return ActionResult.Success();
			}
			catch (Exception ex)
			{
				return FailSend(ex);
			}
		}
	}
}
