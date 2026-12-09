package app.retrofit.triage;

import java.io.IOException;
import java.io.UncheckedIOException;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.security.NoSuchAlgorithmException;
import java.util.HexFormat;
import java.util.List;
import java.util.regex.Pattern;

import org.springframework.core.io.Resource;

import app.retrofit.knowledge.SourceKind;
import app.retrofit.ticket.TicketCategory;
import app.retrofit.ticket.TicketPriority;
import tools.jackson.databind.json.JsonMapper;
import tools.jackson.databind.node.ArrayNode;
import tools.jackson.databind.node.ObjectNode;

/// Triage's system prompt, the same text for every analysis so it stays a cacheable prefix (chat ADR 0008): the
/// instructions, then the prioritization rules and the escalation rules in full, because they are policy and a search
/// could miss them (triage ADR 0001).
///
/// The version is the first 12 hex digits of the SHA-256 of that text and of the answer's schema without its teams,
/// so a change to the instructions, to a rule or to the schema gives a new version by itself. The teams are data read
/// for each analysis, and a new team is no new prompt (triage ADR 0004).
///
/// @param rules the two rules as the sources an answer may cite, in the order they stand in the prompt
record TriagePrompt(String system, String version, List<TriageProposal.Source> rules) {

	static final String NAME = "triage-system";

	/// The longest rationale the validation accepts. The prompt asks for 500 characters, and a rationale a few words
	/// over that is no reason for a repair call.
	static final int RATIONALE_MAX = 600;

	private static final Pattern FRONT_MATTER = Pattern.compile("\\A---\\R(.*?)\\R---\\R", Pattern.DOTALL);

	private static final JsonMapper JSON = JsonMapper.builder().build();

	/// `instructions` is the prompt's own text; each of `ruleArticles` is an article of the knowledge base's corpus,
	/// with its front matter.
	static TriagePrompt read(Resource instructions, List<Resource> ruleArticles) {
		var system = new StringBuilder(text(instructions));
		var rules = ruleArticles.stream().map(article -> {
			var text = text(article);
			var frontMatter = FRONT_MATTER.matcher(text);
			if (!frontMatter.find()) {
				throw new IllegalStateException("The article " + article + " has no front matter");
			}
			var id = field(frontMatter.group(1), "id", article);
			system.append("\n<rules id=\"").append(id).append("\">\n").append(text.substring(frontMatter.end()).strip())
					.append("\n</rules>\n");
			return new TriageProposal.Source(SourceKind.ARTICLE, id, field(frontMatter.group(1), "title", article));
		}).toList();
		return new TriagePrompt(system.toString(), version(system + "\u0000" + schema(List.of())), rules);
	}

	/// The JSON schema of an answer, with `teamNames` as the teams it may choose from. The rationale comes first, so
	/// the model reasons before it commits to the values.
	static String schema(List<String> teamNames) {
		var schema = JSON.createObjectNode().put("type", "object");
		var properties = schema.putObject("properties");
		properties.putObject("rationale").put("type", "string");
		choice(properties.putObject("category"), names(List.of(TicketCategory.values())));
		choice(properties.putObject("priority"), names(List.of(TicketPriority.values())));
		choice(properties.putObject("team"), teamNames);
		properties.putObject("sourceIds").put("type", "array").putObject("items").put("type", "string");
		choice(properties.putObject("doubts").put("type", "array").putObject("items"),
				names(ReviewReason.DOUBTS));
		ArrayNode required = schema.putArray("required");
		properties.propertyNames().forEach(required::add);
		return schema.put("additionalProperties", false).toString();
	}

	private static void choice(ObjectNode property, List<String> values) {
		var allowed = property.put("type", "string").putArray("enum");
		values.forEach(allowed::add);
	}

	static List<String> names(List<? extends Enum<?>> values) {
		return values.stream().<String>map(Enum::name).toList();
	}

	private static String field(String frontMatter, String name, Resource article) {
		return frontMatter.lines()
				.filter(line -> line.startsWith(name + ": "))
				.map(line -> line.substring(name.length() + 2).strip())
				.findFirst()
				.orElseThrow(() -> new IllegalStateException("The article " + article + " has no " + name));
	}

	private static String text(Resource resource) {
		try {
			return resource.getContentAsString(StandardCharsets.UTF_8);
		}
		catch (IOException ex) {
			throw new UncheckedIOException("The triage prompt's " + resource + " cannot be read", ex);
		}
	}

	private static String version(String text) {
		try {
			var digest = MessageDigest.getInstance("SHA-256").digest(text.getBytes(StandardCharsets.UTF_8));
			return HexFormat.of().formatHex(digest).substring(0, 12);
		}
		catch (NoSuchAlgorithmException ex) {
			throw new IllegalStateException("Every JVM provides SHA-256", ex);
		}
	}

}
