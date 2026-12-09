package app.retrofit.chat;

import java.time.Duration;
import java.util.ArrayList;
import java.util.List;
import java.util.function.Supplier;

import org.springframework.beans.factory.annotation.Value;
import org.springframework.boot.test.context.TestConfiguration;
import org.springframework.context.annotation.Bean;

/// The calls the evaluations send to a judge (chat ADR 0025). A call that ends without an answer, an exception of the
/// transport such as an HTTP error or a timeout, is sent again, up to twice, after a pause that keeps a rate-limited
/// key from failing on HTTP 429 (chat ADR 0003); the evaluation's report names every resend. A verdict is a return
/// value and is never sent again, whatever it says: asking until the judge agrees would be a rerun by another name.
/// A call that fails every time throws its last failure, so a rule that stops asking after failed calls (triage ADR
/// 0006) counts only those.
///
/// One per context, shared by the evaluations that judge in it, and public for triage's.
public final class JudgeCalls {

	/// The first send and the two resends.
	static final int ATTEMPTS = 3;

	/// A send that failed and was followed by another: `attempt` is the one that failed, counted from 1.
	public record Resent(int attempt, String failure) {

		/// For a report's list: what happened, to be preceded by what the call was for.
		public String line() {
			return "a judge call was sent again after attempt " + attempt + " of " + ATTEMPTS
					+ " ended without an answer: " + failure;
		}

	}

	private final Duration pause;

	private final List<Resent> resent = new ArrayList<>();

	public JudgeCalls(Duration pause) {
		this.pause = pause;
	}

	/// What `asking` returns, or the last failure of it when it failed every time.
	public <T> T send(Supplier<T> asking) {
		for (var attempt = 1;; attempt++) {
			try {
				return asking.get();
			}
			catch (RuntimeException failure) {
				if (attempt == ATTEMPTS) {
					throw failure;
				}
				record(new Resent(attempt, ChatEvalReport.oneLine(failure)));
				pauseBeforeTheNextAttempt(failure);
			}
		}
	}

	private void pauseBeforeTheNextAttempt(RuntimeException failure) {
		try {
			Thread.sleep(pause);
		}
		catch (InterruptedException ex) {
			Thread.currentThread().interrupt();
			throw failure;
		}
	}

	private synchronized void record(Resent sent) {
		resent.add(sent);
	}

	/// Every resend since the context started, left in place: for the reports of a run that read them once, at its end.
	public synchronized List<Resent> resent() {
		return List.copyOf(resent);
	}

	/// The resends since the last call, for the report of the case that sent them.
	synchronized List<Resent> take() {
		var taken = List.copyOf(resent);
		resent.clear();
		return taken;
	}

	/// A report's section on the calls that were sent again; nothing when none was.
	public static String section(List<String> lines) {
		if (lines.isEmpty()) {
			return "";
		}
		return "\nJudge calls sent again (a call that ends without an answer is sent again, up to twice; a verdict is "
				+ "never sent again, chat ADR 0025):\n" + lines.stream().map(line -> "- " + line + "\n")
						.reduce("", String::concat);
	}

	/// The judge's calls in a context.
	@TestConfiguration(proxyBeanMethods = false)
	public static class Wiring {

		@Bean
		JudgeCalls judgeCalls(@Value("${retrofit.eval.delay:4s}") Duration delay) {
			return new JudgeCalls(delay);
		}

	}

}
