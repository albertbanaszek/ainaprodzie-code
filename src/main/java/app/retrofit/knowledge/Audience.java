package app.retrofit.knowledge;

import java.util.UUID;

import app.retrofit.organization.Caller;

/// The readers a read of the knowledge base is made for (knowledge ADR 0001): support staff read every chunk, the
/// customers of one organization the public chunks and their organization's, and support staff working on one
/// organization's ticket the public and internal chunks and that organization's. Public because the chat's tool
/// searches for the signed-in caller, and triage searches and reads the SLA addenda as [SupportFor] the ticket's
/// organization (triage ADR 0001).
public sealed interface Audience {

	/// The audience a signed-in caller belongs to.
	static Audience of(Caller caller) {
		return switch (caller) {
			case Caller.Support _ -> new Support();
			case Caller.Customer customer -> new Customer(customer.organizationId());
		};
	}

	record Support() implements Audience {
	}

	record Customer(UUID organizationId) implements Audience {
	}

	/// No signed-in caller is one: with every organization's chunks, another organization's SLA addendum could decide
	/// a ticket's priority.
	record SupportFor(UUID organizationId) implements Audience {
	}

}
