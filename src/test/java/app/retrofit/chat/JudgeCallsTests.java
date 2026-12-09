package app.retrofit.chat;

import static org.assertj.core.api.Assertions.assertThat;
import static org.assertj.core.api.Assertions.assertThatThrownBy;

import java.time.Duration;
import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.atomic.AtomicInteger;

import org.junit.jupiter.api.Test;

/// A call of a judge that ends without an answer is sent again, up to twice, in every evaluation, and the report says
/// so (chat ADR 0025). A verdict, whatever it is, is never sent again.
class JudgeCallsTests {

	private final JudgeCalls calls = new JudgeCalls(Duration.ZERO);

	@Test
	void aCallThatFailsOnceInTransportIsSentAgainAndTheReportSaysSo() {
		var sent = new AtomicInteger();

		var verdict = calls.send(() -> {
			if (sent.incrementAndGet() == 1) {
				throw new IllegalStateException("HTTP 503 from the judge");
			}
			return "yes";
		});

		assertThat(verdict).isEqualTo("yes");
		assertThat(sent).hasValue(2);
		assertThat(calls.resent()).singleElement().satisfies(resent -> {
			assertThat(resent.attempt()).isEqualTo(1);
			assertThat(resent.failure()).contains("HTTP 503 from the judge");
		});
		assertThat(JudgeCalls.section(calls.resent().stream().map(JudgeCalls.Resent::line).toList()))
				.contains("sent again after attempt 1 of 3", "HTTP 503 from the judge");
	}

	@Test
	void aCallThatFailsEveryTimeIsSentAgainTwiceAndThenFailsWithItsLastFailure() {
		var sent = new AtomicInteger();

		assertThatThrownBy(() -> calls.send(() -> {
			throw new IllegalStateException("timeout " + sent.incrementAndGet());
		})).hasMessage("timeout 3");

		assertThat(sent).hasValue(3);
		assertThat(calls.resent()).extracting(JudgeCalls.Resent::attempt).containsExactly(1, 2);
	}

	@Test
	void aVerdictIsNeverSentAgainWhateverItSays() {
		var sent = new ArrayList<String>();

		calls.send(() -> sent.add("no"));

		assertThat(sent).hasSize(1);
		assertThat(calls.resent()).isEmpty();
	}

	@Test
	void aFailureOfTheTestItselfIsNotATransportFailure() {
		var sent = new AtomicInteger();

		assertThatThrownBy(() -> calls.send(() -> {
			sent.incrementAndGet();
			throw new AssertionError("not a transport failure");
		})).isInstanceOf(AssertionError.class);

		assertThat(sent).hasValue(1);
	}

	@Test
	void takeEmptiesWhatWasRecordedAndNoResendHasNoSection() {
		var sent = new AtomicInteger();
		calls.send(() -> {
			if (sent.incrementAndGet() == 1) {
				throw new IllegalStateException("reset");
			}
			return "yes";
		});

		assertThat(calls.take()).hasSize(1);
		assertThat(calls.take()).isEmpty();
		assertThat(JudgeCalls.section(List.of())).isEmpty();
	}

}
