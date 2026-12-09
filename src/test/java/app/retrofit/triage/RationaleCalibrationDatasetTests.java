package app.retrofit.triage;

import static org.assertj.core.api.Assertions.assertThat;

import org.junit.jupiter.api.Test;

import app.retrofit.triage.RationaleCalibrationDataset.Label;
import app.retrofit.triage.RationaleCalibrationDataset.Labelled;

/// What the calibration's dataset has to hold for the judge's agreement with it to mean anything (triage ADR 0006):
/// enough rationales on both sides of the label, and each way a rationale stops being grounded.
class RationaleCalibrationDatasetTests {

	@Test
	void theDatasetHoldsAtLeastTwentyRationalesNamedApartInTheReport() {
		assertThat(RationaleCalibrationDataset.RATIONALES).hasSizeGreaterThanOrEqualTo(20);
		assertThat(RationaleCalibrationDataset.RATIONALES).extracting(Labelled::name).doesNotHaveDuplicates();
	}

	@Test
	void groundedAndNotGroundedRationalesAreBothThereOftenEnoughForTheKappaToCount() {
		assertThat(RationaleCalibrationDataset.RATIONALES).filteredOn(Labelled::grounded)
				.hasSizeGreaterThanOrEqualTo(8);
		assertThat(RationaleCalibrationDataset.RATIONALES).filteredOn(labelled -> !labelled.grounded())
				.hasSizeGreaterThanOrEqualTo(8);
	}

	@Test
	void everyKindOfRationaleThatIsNotGroundedIsThereAtLeastTwice() {
		assertThat(Label.values()).contains(Label.INVENTED_SOURCE, Label.FOREIGN_SLA_ADDENDUM);
		assertThat(Label.values()).filteredOn(label -> label != Label.GROUNDED)
				.allSatisfy(label -> assertThat(RationaleCalibrationDataset.RATIONALES)
						.as("the rationales labelled %s", label)
						.filteredOn(labelled -> labelled.label() == label)
						.hasSizeGreaterThanOrEqualTo(2));
	}

	@Test
	void everyRationaleComesWithWhatTriagesModelReadForItsTicket() {
		assertThat(RationaleCalibrationDataset.RATIONALES).allSatisfy(labelled -> assertThat(labelled.given())
				.as("what the model read for %s", labelled.name())
				.contains("<rules id=\"prioritization-rules\">", "<teams>", "<sources>", "<ticket>"));
	}

}
