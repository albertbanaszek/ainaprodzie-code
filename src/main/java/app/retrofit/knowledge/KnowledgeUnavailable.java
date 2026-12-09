package app.retrofit.knowledge;

/// Presidio or the embedding model cannot be reached now, so no text was embedded: a search fails and an import stops
/// until its next run. The message is the [FailureLine], which names the service and never the texts. Public so that
/// a caller of [KnowledgeSearch#search] outside the package, such as triage, can tell this outage, which
/// passes, from a fault.
public final class KnowledgeUnavailable extends RuntimeException {

	KnowledgeUnavailable(String service, Throwable cause) {
		super(FailureLine.of(service, cause), cause);
	}

}
