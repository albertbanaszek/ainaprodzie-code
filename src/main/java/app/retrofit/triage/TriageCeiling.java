package app.retrofit.triage;

import static io.swagger.v3.oas.annotations.media.Schema.RequiredMode.REQUIRED;

import io.swagger.v3.oas.annotations.media.Schema;

/// The ceiling over every organization's triage mode.
record TriageCeiling(@Schema(requiredMode = REQUIRED) TriageMode mode) {
}
