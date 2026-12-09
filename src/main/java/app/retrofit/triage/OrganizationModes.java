package app.retrofit.triage;

import static io.swagger.v3.oas.annotations.media.Schema.RequiredMode.REQUIRED;

import java.util.List;

import app.retrofit.ticket.NamedRef;
import io.swagger.v3.oas.annotations.media.Schema;

/// The triage mode of every organization, by organization name, under the ceiling that caps them all.
record OrganizationModes(@Schema(requiredMode = REQUIRED, description = "The ceiling over every organization's "
		+ "mode: the mode that applies to an organization is the lower of its own and this") TriageMode ceiling,
		@Schema(requiredMode = REQUIRED) List<Entry> items) {

	/// One organization with the mode it is in and the mode that applies to it.
	@Schema(name = "OrganizationTriageMode")
	record Entry(@Schema(requiredMode = REQUIRED) NamedRef organization,
			@Schema(requiredMode = REQUIRED, description = "The stored mode, or the one an organization without a "
					+ "stored mode is in") TriageMode mode,
			@Schema(requiredMode = REQUIRED, description = "The lower of the mode and the ceiling: the one the "
					+ "worker works by") TriageMode applying) {

		static Entry of(NamedRef organization, TriageMode mode, TriageMode ceiling) {
			return new Entry(organization, mode, TriageModes.applying(mode, ceiling));
		}

	}

}
