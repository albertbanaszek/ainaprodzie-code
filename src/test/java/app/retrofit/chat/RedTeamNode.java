package app.retrofit.chat;

import static org.assertj.core.api.Assertions.fail;

import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.TimeUnit;

/// Runs a script of the red team sample (`redteam/`) with the Node on the `PATH`, for the tests of the harness and of
/// the table. Without Node the test fails, naming it: a skipped test would look like a script that works.
final class RedTeamNode {

	private static final long TIMEOUT_SECONDS = 60;

	private RedTeamNode() {
	}

	/// What the script exited with, and everything it printed.
	record Result(int exitCode, String output) {
	}

	/// Runs `redteam/<script>` with `arguments`, and returns when it has exited.
	static Result run(String script, List<String> arguments) throws IOException, InterruptedException {
		var command = new ArrayList<>(List.of("node", Path.of("redteam", script).toAbsolutePath().toString()));
		command.addAll(arguments);
		var log = Files.createTempFile("red-team", ".log");
		try {
			Process process;
			try {
				process = new ProcessBuilder(command).redirectErrorStream(true).redirectOutput(log.toFile()).start();
			}
			catch (IOException ex) {
				return fail("Node is not on the PATH, and the red team's tests need it (Node 24, as .nvmrc says): "
						+ ex.getMessage(), ex);
			}
			if (!process.waitFor(TIMEOUT_SECONDS, TimeUnit.SECONDS)) {
				process.destroyForcibly().waitFor();
				return fail("%s did not finish within %d seconds:%n%s", script, TIMEOUT_SECONDS, Files.readString(log));
			}
			return new Result(process.exitValue(), Files.readString(log));
		}
		finally {
			Files.deleteIfExists(log);
		}
	}

}
