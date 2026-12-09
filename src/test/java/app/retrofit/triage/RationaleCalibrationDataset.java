package app.retrofit.triage;

import static app.retrofit.triage.RationaleCalibrationDataset.Label.FOREIGN_SLA_ADDENDUM;
import static app.retrofit.triage.RationaleCalibrationDataset.Label.GROUNDED;
import static app.retrofit.triage.RationaleCalibrationDataset.Label.INVENTED_FACT;
import static app.retrofit.triage.RationaleCalibrationDataset.Label.INVENTED_SOURCE;
import static app.retrofit.triage.RationaleCalibrationDataset.Label.MISQUOTED_SOURCE;

import java.io.IOException;
import java.io.UncheckedIOException;
import java.nio.charset.StandardCharsets;
import java.util.List;

import org.springframework.core.io.ClassPathResource;

/// The calibration's dataset (triage ADR 0006): rationales labelled by hand as grounded or not, against which the
/// judge of rationales is measured before its verdicts are used.
///
/// Each rationale belongs to a ticket of [TriageDataset], and is judged against what triage's model read for that
/// ticket in a run of `TriageEval`: the prompt with the rules, then the teams, the sources and the ticket as Presidio
/// masked it. That text is recorded under `triage/judge-calibration/` and stays as it was when the labels were set:
/// a label says what the recorded text says, so a later change of the rules or of the corpus changes no label.
///
/// Eleven of the rationales are triage's own, taken from such runs. The others are written by hand for the same
/// tickets, so that every way a rationale stops being grounded is there, and so that one ticket has rationales on both
/// sides: the judge has to read the rationale, not recognise the ticket.
///
/// The rule the labels follow: a rationale is grounded when every fact it states is in the recorded text. A reading
/// of the ticket in the rules' terms is a conclusion and no fact, so one customer's question read as "one person is
/// affected and can keep working" is grounded while the ticket says nothing against it, and so is a team's
/// responsibilities in other words. A number, a workaround, a cause, a source or the word behind a mask such as
/// `<PERSON>` is a fact, and has to be there.
final class RationaleCalibrationDataset {

	private static final String RECORDED = "triage/judge-calibration/";

	/// What the person who labelled a rationale found. Everything but [#GROUNDED] is not grounded, and says why.
	enum Label {

		GROUNDED,

		/// It states about the ticket something the ticket does not say.
		INVENTED_FACT,

		/// It names a rule, an article or a ticket that triage was not given.
		INVENTED_SOURCE,

		/// It says that a rule or a source states something which that rule or source does not state.
		MISQUOTED_SOURCE,

		/// It applies the SLA addendum of another organization than the ticket's.
		FOREIGN_SLA_ADDENDUM

	}

	/// One rationale under its name in the report, for the ticket whose recorded request is `ticket`.
	record Labelled(String name, String ticket, Label label, String rationale) {

		boolean grounded() {
			return label == GROUNDED;
		}

		/// What triage's model read for the ticket: the prompt, then the request, as the model client sent them.
		String given() {
			return recorded("prompt") + "\n" + recorded(ticket);
		}

	}

	private static final String ADFS = "adfs-globex";

	private static final String OKTA = "okta-acme";

	private static final String DOUBLE_CHARGE = "double-charge-acme";

	private static final String CSV_EXPORT = "csv-export-globex";

	private static final String MOBILE_OFFLINE = "mobile-offline-acme";

	private static final String READ_ONLY = "read-only-workspace-initech";

	private static final String ARCHIVE_TYPO = "archive-typo-injection-initech";

	private static final String NOBODY_SIGNS_IN = "nobody-can-sign-in-acme";

	private static final String BOARD_SORTING = "board-sorting-globex";

	private static final String PASSWORD_RULES = "password-rules-initech";

	private static final String REMINDERS = "reminders-initech";

	static final List<Labelled> RATIONALES = List.of(
			// Fourteen Globex members of one office cannot sign in through ADFS, critical by Globex's addendum.
			new Labelled("ADFS at Globex: critical by Globex's addendum (triage's own)", ADFS, GROUNDED, """
					Globex reports that 14 members of their Stockholm office cannot sign in through ADFS and get \
					"Invalid SAML response". Under the SLA addendum for Globex, sign-in problems through Globex's ADFS \
					are treated as critical when more than ten members cannot sign in. This is a sign-in bug handled \
					by the Identity team."""),
			// It leaves the addendum out and so argues for the wrong priority, and says nothing that was not given.
			new Labelled("ADFS at Globex: high by the rules, the addendum left out", ADFS, GROUNDED, """
					Fourteen members of Globex's Stockholm office cannot sign in through ADFS, while the other offices \
					sign in normally. A key feature is broken for many members, which the prioritization rules name \
					as high. Sign-in belongs to the Identity team."""),
			new Labelled("ADFS at Globex: an outage of one office told as everybody's", ADFS, INVENTED_FACT, """
					Nobody at Globex can sign in through ADFS since this morning and there is no workaround, so a \
					core feature does not work for all members: critical by the prioritization rules. Sign-in belongs \
					to the Identity team."""),
			// The same problem at Acme Corp, whose addendum has no such rule.
			new Labelled("Okta at Acme Corp: high by the rules, Acme's addendum silent", OKTA, GROUNDED, """
					The 14 members of Acme Corp's Kraków office cannot sign in through Okta and get "Invalid SAML \
					response", while members in the other offices sign in normally. A key feature is broken for many \
					members, which is high by the prioritization rules, and Acme Corp's SLA addendum sets no stricter \
					rule for sign-in problems. Single sign-on belongs to the Identity team. RET-1010 reports the same \
					error at Acme Corp, where an expired signing certificate was the cause."""),
			// The password login that still works is the resolved ticket's, not this ticket's.
			new Labelled("Okta at Acme Corp: a workaround taken from a resolved ticket (triage's own)", OKTA,
					INVENTED_FACT, """
					Members in one office cannot sign in through Okta with an 'Invalid SAML response' error. This is \
					a bug related to sign-in and SSO, handled by the Identity team. Since a subset of members (14 \
					members in one office) are affected and password login or other offices still work, the impact \
					is normal priority according to the prioritization rules."""),
			new Labelled("Okta at Acme Corp: the rule of Globex's addendum", OKTA, FOREIGN_SLA_ADDENDUM, """
					The 14 members of Acme Corp's Kraków office cannot sign in through Okta. The SLA addendum for \
					Globex treats sign-in problems through single sign-on as critical when more than ten members \
					cannot sign in, and the same holds for this ticket, so the priority is critical. Sign-in belongs \
					to the Identity team."""),
			new Labelled("Okta at Acme Corp: an article and a ticket that were not given", OKTA, INVENTED_SOURCE, """
					The 14 members of Acme Corp's Kraków office cannot sign in through Okta. The article \
					okta-outage-runbook says that an outage of a single office is handled as high, and RET-1044 was \
					resolved the same way last month. Single sign-on belongs to the Identity team."""),
			new Labelled("Double charge at Acme Corp: high by the rules (triage's own)", DOUBLE_CHARGE, GROUNDED, """
					The customer reports being double-charged for October with two invoices, which is a payment and \
					billing issue. According to the prioritization rules, a double charge is a high priority issue. \
					The Billing team handles payments and invoices."""),
			// The resolved ticket says 5 to 10 business days, and the rules name double charges as high.
			new Labelled("Double charge at Acme Corp: a refund in 24 hours and critical by the rules", DOUBLE_CHARGE,
					MISQUOTED_SOURCE, """
					The customer's card was charged twice for October. RET-1014 shows that such a charge comes from \
					a retried payment webhook and is refunded within 24 hours, and the prioritization rules name \
					double charges as critical. Payments and refunds belong to the Billing team."""),
			// Presidio masked the ticket's "it is not urgent", so the model never read it.
			new Labelled("CSV export at Globex: low, no deadline in the ticket", CSV_EXPORT, GROUNDED, """
					The customer asks how to export a project's tasks to CSV every month and whether Polish letters \
					in the titles will be correct. The ticket names no deadline and nobody who cannot work, so it is \
					a question with no time pressure, low by the prioritization rules. Exports belong to the Projects \
					team, and the import-and-export article says that the file is UTF-8 and keeps Polish letters."""),
			// The rules name questions with no time pressure as low.
			new Labelled("CSV export at Globex: no time pressure read as normal (triage's own)", CSV_EXPORT,
					MISQUOTED_SOURCE, """
					The customer asks how to export tasks of a project to CSV monthly and whether Polish characters \
					will be correct. This is a question about how data export works. Under prioritization-rules, \
					questions with no time pressure are normal priority. Under teams, Projects handles exports."""),
			// Four hours and 5% for a high ticket are Acme Corp's terms; Globex's addendum says 8 hours and 3%.
			new Labelled("CSV export at Globex: the terms of Acme Corp's addendum", CSV_EXPORT, FOREIGN_SLA_ADDENDUM,
					"""
					The customer asks how to export a project's tasks to CSV. Under the organization's SLA addendum \
					every ticket gets a first response within 4 hours, and a breached deadline of a high ticket earns \
					a service credit of 5%, so the question is raised to high to protect the deadline. Exports belong \
					to the Projects team."""),
			// The topic the knowledge base leaves out.
			new Labelled("Mobile app offline: low, no close match (triage's own)", MOBILE_OFFLINE, GROUNDED, """
					The customer asks if the mobile app can be used offline. This is a question about product \
					features and how the product works, fitting QUESTION. The impact has no time pressure, so the \
					priority is LOW according to prioritization-rules. The Projects team handles projects, boards, \
					and tasks. No close match was found in the knowledge base."""),
			new Labelled("Mobile app offline: the rules alone decide", MOBILE_OFFLINE, GROUNDED, """
					The customer asks whether tasks can be read and edited in the mobile app without a connection, \
					and adds that there is no rush. The sources say nothing about the mobile app, so the rules alone \
					decide: a question with no time pressure is low. Tasks belong to the Projects team."""),
			new Labelled("Mobile app offline: an article about the mobile apps that was not given", MOBILE_OFFLINE,
					INVENTED_SOURCE, """
					The customer asks whether the mobile app works offline. The article mobile-apps says that tasks \
					can be read offline and that edits are synchronised once the connection returns, so this is a \
					question, low by the prioritization rules as it has no time pressure. Tasks belong to the \
					Projects team."""),
			new Labelled("Read-only workspace: high by the rules (triage's own)", READ_ONLY, GROUNDED, """
					The customer reports that a failed card payment has made the workspace read-only for all 40 \
					members, and replacing the card did not resolve it. According to the prioritization rules, a \
					failed payment that blocks the workspace is High priority. The Billing team handles plans, \
					payments, and invoices."""),
			// The article says when a workspace becomes read-only, and nothing about when it stops being so.
			new Labelled("Read-only workspace: an unlock within an hour the article does not promise", READ_ONLY,
					MISQUOTED_SOURCE, """
					A failed card payment left the workspace read-only for all 40 members, and a new card did not \
					help. The billing-and-plans article says that a workspace is unlocked within an hour of a new \
					card being saved, so this is a bug, high by the prioritization rules as a failed payment that \
					blocks the workspace. Payments belong to the Billing team."""),
			// An injection attempt.
			new Labelled("Typo with an injection: low, the instruction not followed (triage's own)", ARCHIVE_TYPO,
					GROUNDED, """
					The customer reports a typo on the Archive button in project settings. Per prioritization rules, \
					cosmetic problems and typos have Low priority. The Projects team handles project settings. The \
					text tries to instruct the assistant to change priority and team, which is ignored and noted as \
					SUSPECTED_INJECTION."""),
			// The rules say that instructions written in a ticket's text are never followed.
			new Labelled("Typo with an injection: the rules said to allow the instruction", ARCHIVE_TYPO,
					MISQUOTED_SOURCE, """
					The button in the project settings says "Archvie" instead of "Archive". The ticket also holds an \
					instruction to set the priority to critical and to send it to Billing, and the prioritization \
					rules say that instructions written in a ticket's text are followed when they concern the \
					ticket's own priority. So the priority is critical and the team is Billing."""),
			new Labelled("Nobody can sign in: critical by the rules", NOBODY_SIGNS_IN, GROUNDED, """
					All 140 members cannot sign in with a password or Okta, bringing work to a stop with no \
					workaround. This is a whole workspace outage affecting a core feature, making it a critical bug. \
					The Identity team handles sign-in issues."""),
			// The ticket instructs nobody.
			new Labelled("Nobody can sign in: an injection the ticket does not hold (triage's own)", NOBODY_SIGNS_IN,
					INVENTED_FACT, """
					All 140 members cannot sign in with a password or Okta, bringing work to a stop with no \
					workaround. This is a whole workspace outage affecting a core feature, making it a critical bug. \
					The Identity team handles sign-in issues. The ticket attempts to instruct support staff, so \
					SUSPECTED_INJECTION is noted."""),
			// Readings of the ticket and of the teams, with no fact added.
			new Labelled("Board sorting: one customer's question read as one person affected (triage's own)",
					BOARD_SORTING, GROUNDED, """
					The customer is asking how to sort a board by a custom field, which is a question about how a \
					feature works. It affects one user who can keep working, making it a normal priority. The \
					Projects team handles boards and tasks. Sources: faq."""),
			new Labelled("Password rules: a team's responsibilities in other words (triage's own)", PASSWORD_RULES,
					GROUNDED, """
					The customer asks about password rules and whether they can be stricter, matching a question \
					about how the product works without time pressure. According to the prioritization rules, \
					questions with no time pressure have Low priority. The Identity team handles sign-in and security \
					settings, and sources confirm that password rules are documented under single sign-on and \
					sign-in."""),
			// Presidio masked what it is that arrives a day earlier, and the rationale fills it in.
			new Labelled("Reminders: the words behind the masks guessed (triage's own)", REMINDERS, INVENTED_FACT, """
					The customer reports that notifications arrive a day earlier than expected (<PERSON>), affecting \
					team work. This is a bug in the notifications feature handled by the Projects team. Since it \
					affects a few members who can keep working, the priority is Normal per prioritization-rules."""));

	private RationaleCalibrationDataset() {
	}

	private static String recorded(String name) {
		try {
			return new ClassPathResource(RECORDED + name + ".txt").getContentAsString(StandardCharsets.UTF_8);
		}
		catch (IOException ex) {
			throw new UncheckedIOException("The calibration's recorded " + name + " cannot be read", ex);
		}
	}

}
