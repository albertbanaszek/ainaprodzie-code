/// Triage: every newly raised ticket is analysed in the background into a triage proposal of a category, a priority
/// and a team, by a fixed workflow with one model call (triage ADR 0001). It depends on the tickets, the knowledge
/// base, organizations and personal data, and nothing depends on it (triage ADR 0002).
@NullMarked
package app.retrofit.triage;

import org.jspecify.annotations.NullMarked;
