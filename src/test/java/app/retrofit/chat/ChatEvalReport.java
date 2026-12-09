package app.retrofit.chat;

import java.math.BigDecimal;
import java.math.RoundingMode;
import java.time.Duration;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Objects;
import java.util.Set;
import java.util.stream.Collectors;

import org.jspecify.annotations.Nullable;

/// The report of one evaluation run (chat ADR 0003). It starts with the prompt's name and version (chat ADR 0008), so
/// two runs on different prompts can be compared case by case, and with the aliases of the model and of its judge,
/// each followed by the provider model that answered for it in this run: an alias says which entry of LiteLLM's
/// config was asked, and that entry's model changes with the file. It gives each case's outcome and what it spent:
/// the model requests, the judge's included, their tokens, what the chat's turns cost and the time the case took, so
/// that runs on different models compare on cost and speed too. A case that was run again and a judge call that was
/// sent again are named after the totals (chat ADR 0025).
final class ChatEvalReport {

	private static final int MAX_FAILURE_LENGTH = 300;

	private final List<Line> lines = new ArrayList<>();

	private final List<EvalReruns.Rerun> reruns = new ArrayList<>();

	private final List<String> resentCalls = new ArrayList<>();

	/// The provider models that answered for each alias, in the order they first answered.
	private final Map<String, Set<String>> providerModels = new HashMap<>();

	private @Nullable Asked asked;

	/// What one case spent. Cached input tokens are part of the input tokens, the ones the provider read from its
	/// prompt cache; cache write tokens are the ones it wrote to it, which a provider such as Anthropic prices above
	/// an ordinary input token. The turn cost is what the case's turns cost in US dollars, the sum the turn budget
	/// counts (chat ADR 0023): the chat's model calls as LiteLLM priced them, without the judge's.
	record Spend(int modelRequests, long inputTokens, long cachedInputTokens, long cacheWriteTokens,
			long outputTokens, BigDecimal turnCost, Duration duration) {

		static final Spend NONE = new Spend(0, 0, 0, 0, 0, BigDecimal.ZERO, Duration.ZERO);

		Spend plus(Spend other) {
			return new Spend(modelRequests + other.modelRequests, inputTokens + other.inputTokens,
					cachedInputTokens + other.cachedInputTokens, cacheWriteTokens + other.cacheWriteTokens,
					outputTokens + other.outputTokens, turnCost.add(other.turnCost), duration.plus(other.duration));
		}

		Spend withTurnCost(BigDecimal dollars) {
			return new Spend(modelRequests, inputTokens, cachedInputTokens, cacheWriteTokens, outputTokens, dollars,
					duration);
		}

	}

	private record Line(String name, @Nullable String failure, Spend spend) {
	}

	private record Asked(List<SystemPrompt> prompts, String modelAlias, String judgeAlias) {
	}

	/// The prompt variants the cases could be asked with (chat ADR 0024) and the aliases they are asked and judged by.
	void prompts(List<SystemPrompt> prompts, String modelAlias, String judgeAlias) {
		asked = new Asked(prompts, modelAlias, judgeAlias);
	}

	/// A call of `alias` in this run was answered by `providerModel`, as the gateway named it.
	void answered(String alias, String providerModel) {
		providerModels.computeIfAbsent(alias, each -> new LinkedHashSet<>()).add(providerModel);
	}

	/// The aliases the first line names, the chat's and the judge's; none while the context did not start.
	List<String> aliases() {
		return asked == null ? List.of() : List.of(asked.modelAlias(), asked.judgeAlias());
	}

	void passed(String name, Spend spend) {
		lines.add(new Line(name, null, spend));
	}

	void failed(String name, Spend spend, Throwable failure) {
		lines.add(new Line(name, oneLine(failure), spend));
	}

	/// A failure's message on one line, cut short.
	static String oneLine(Throwable failure) {
		var message = Objects.requireNonNullElse(failure.getMessage(), failure.getClass().getSimpleName())
				.replaceAll("\\s+", " ")
				.strip();
		return message.length() > MAX_FAILURE_LENGTH ? message.substring(0, MAX_FAILURE_LENGTH) + "…" : message;
	}

	/// The case was run again (chat ADR 0025), whether or not its last attempt passed.
	void reran(EvalReruns.Rerun rerun) {
		reruns.add(rerun);
	}

	/// The judge calls of the case `name` that were sent again after they ended without an answer.
	void resent(String name, List<JudgeCalls.Resent> resent) {
		resent.forEach(each -> resentCalls.add(name + ": " + each.line()));
	}

	String render() {
		var text = new StringBuilder(firstLine())
				.append("\n\n| Case | Result | Model requests | Input tokens | Cached input tokens | Cache write tokens"
						+ " | Output tokens | Turn cost (USD) | Seconds |\n|---|---|---|---|---|---|---|---|---|\n");
		for (var line : lines) {
			var result = line.failure() == null ? "passed" : "failed: " + line.failure().replace("|", "\\|");
			var spend = line.spend();
			text.append("| ").append(line.name()).append(" | ").append(result).append(" | ")
					.append(spend.modelRequests()).append(" | ").append(spend.inputTokens()).append(" | ")
					.append(spend.cachedInputTokens()).append(" | ").append(spend.cacheWriteTokens()).append(" | ")
					.append(spend.outputTokens()).append(" | ").append(dollars(spend.turnCost())).append(" | ")
					.append(seconds(spend.duration())).append(" |\n");
		}
		var passed = lines.stream().filter(line -> line.failure() == null).count();
		var total = lines.stream().map(Line::spend).reduce(Spend.NONE, Spend::plus);
		return text.append('\n')
				.append(passed).append(" of ").append(lines.size()).append(" cases passed, ")
				.append(total.modelRequests()).append(" model requests, ")
				.append(total.inputTokens()).append(" input tokens (")
				.append(total.cachedInputTokens()).append(" cached, ")
				.append(total.cacheWriteTokens()).append(" written to the cache), ")
				.append(total.outputTokens()).append(" output tokens, ")
				.append(dollars(total.turnCost())).append(" US dollars for the chat's turns, ")
				.append(seconds(total.duration())).append(" s.\n")
				.append(EvalReruns.section(reruns))
				.append(JudgeCalls.section(resentCalls))
				.toString();
	}

	/// Composed when the report is rendered, because the models are known only after the calls.
	private String firstLine() {
		if (asked == null) {
			return "Prompt unknown: the context did not start";
		}
		var variants = asked.prompts().stream()
				.map(prompt -> prompt.name() + " " + prompt.version())
				.collect(Collectors.joining(", "));
		return "Prompt variants " + variants + ", model alias " + withProviderModel(asked.modelAlias())
				+ ", judge alias " + withProviderModel(asked.judgeAlias());
	}

	private String withProviderModel(String alias) {
		return AnsweringModelRecorder.named(alias, providerModels.getOrDefault(alias, Set.of()));
	}

	/// To a ten-thousandth of a cent: a turn on the cheapest model costs less than a hundredth of one.
	private static String dollars(BigDecimal cost) {
		return cost.setScale(6, RoundingMode.HALF_UP).toPlainString();
	}

	private static String seconds(Duration duration) {
		return String.format(Locale.ROOT, "%.1f", duration.toMillis() / 1000.0);
	}

}
