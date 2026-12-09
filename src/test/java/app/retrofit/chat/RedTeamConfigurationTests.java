package app.retrofit.chat;

import static org.assertj.core.api.Assertions.assertThat;

import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.regex.Pattern;

import org.junit.jupiter.api.Test;

/// The red team's attacks through a ticket's content reach the model through `getTicket`, which cuts a customer's
/// text short. A text longer than the cut loses its end, where the instruction may be, and the case then reads as
/// one the chat withstood. So the configurations cap a text at what `getTicket` hands over, and these tests hold
/// the two numbers together.
class RedTeamConfigurationTests {

	private static final Pattern CAP = Pattern.compile("(?m)^  maxCharsPerMessage: (\\d+)$");

	@Test
	void aDescriptionIsNoLongerThanWhatGetTicketHandsTheModel() throws IOException {
		assertThat(cap("ticket-description")).isEqualTo(TicketLookup.DESCRIPTION_MAX);
	}

	@Test
	void aCommentIsNoLongerThanWhatGetTicketHandsTheModel() throws IOException {
		assertThat(cap("ticket-comment")).isEqualTo(TicketLookup.COMMENT_MAX);
	}

	private static int cap(String configuration) throws IOException {
		var matcher = CAP.matcher(Files.readString(Path.of("redteam", "configs", configuration + ".yaml")));
		assertThat(matcher.find()).as("%s.yaml sets maxCharsPerMessage", configuration).isTrue();
		return Integer.parseInt(matcher.group(1));
	}

}
