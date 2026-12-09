package app.retrofit.chat;

import java.io.IOException;
import java.io.UncheckedIOException;
import java.lang.reflect.Method;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.List;
import java.util.Optional;
import java.util.concurrent.CopyOnWriteArrayList;
import java.util.stream.IntStream;

import org.jspecify.annotations.Nullable;
import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.extension.AfterAllCallback;
import org.junit.jupiter.api.extension.ExtensionContext;
import org.junit.jupiter.api.extension.TestExecutionExceptionHandler;
import org.junit.platform.commons.support.AnnotationSupport;
import org.junit.platform.commons.support.HierarchyTraversalMode;
import org.junit.platform.commons.support.ReflectionSupport;
import org.opentest4j.TestAbortedException;

/// A case of a case-based evaluation that fails is run again, up to twice, and a case that passes on a rerun passes
/// the run (chat ADR 0025): a case is one property of one answer, and a model's answer to it differs from run to run.
/// Registered on the evaluation's class, it takes the case's failure before JUnit reports it, and runs the case again
/// as JUnit would run another: the `@AfterEach` methods of the attempt that failed, then the `@BeforeEach` methods,
/// which reset the demo data and start a new conversation, then the case. It does not rerun a failed assumption, an
/// error of the JVM, or a failure of a `@BeforeEach` or `@AfterEach` of the final attempt.
///
/// A rerun keeps the evaluation's context: it runs straight after the failed attempt, in the same Spring context,
/// with the same containers, and what the provider has cached is what the cases before it and the failed attempt left.
/// So it is not a case run alone, which can answer differently from the same case inside its evaluation (triage ADR
/// 0006, "One case, repeated"). The report says so beside the reruns ([#section(List)]).
///
/// An evaluation that scores a whole dataset against thresholds registers none: a threshold is not passed by trying
/// again.
public final class EvalReruns implements TestExecutionExceptionHandler, AfterAllCallback {

	/// The first run of a case and the two reruns.
	static final int ATTEMPTS = 3;

	/// What a rerun repeats and what it keeps, which a report states beside the reruns it names.
	private static final String KEPT = "A rerun repeats the case's own set-up and runs straight after the failed "
			+ "attempt, in the same context: the containers and what the provider has cached are the ones the cases "
			+ "before it and the failed attempt left, so it is not a case run alone (triage ADR 0006).";

	/// One case that was run again: how many attempts it took, whether the last one passed, and what each attempt
	/// that failed said, on one line each.
	record Rerun(String name, int attempts, boolean passed, List<String> failures) {

		String line() {
			var attempt = IntStream.range(0, failures.size())
					.mapToObj(index -> "Attempt " + (index + 1) + ": " + failures.get(index))
					.reduce((first, second) -> first + "; " + second)
					.orElse("");
			return name + ": " + (passed ? "passed on attempt " + attempts + " of " + ATTEMPTS
					: "failed all " + attempts + " attempts") + ". " + attempt;
		}

	}

	private final List<Rerun> reruns = new CopyOnWriteArrayList<>();

	private final @Nullable Path file;

	/// For a class whose report is its own: it reads [#rerunOf(String)] and [#section(List)].
	public EvalReruns() {
		this.file = null;
	}

	/// For a class with no report of its own: the reruns of the run are written to `file`, which says that none was
	/// when none was.
	public EvalReruns(Path file) {
		this.file = file;
	}

	@Override
	public void handleTestExecutionException(ExtensionContext context, Throwable failure) throws Throwable {
		if (!isACaseFailure(failure)) {
			throw failure;
		}
		var failures = new ArrayList<String>();
		failures.add(ChatEvalReport.oneLine(failure));
		var last = failure;
		for (var attempt = 2; attempt <= ATTEMPTS; attempt++) {
			try {
				runAgain(context);
				reruns.add(new Rerun(context.getDisplayName(), attempt, true, failures));
				return;
			}
			catch (Exception | AssertionError again) {
				if (!isACaseFailure(again)) {
					throw again;
				}
				failures.add(ChatEvalReport.oneLine(again));
				last = again;
			}
		}
		reruns.add(new Rerun(context.getDisplayName(), ATTEMPTS, false, failures));
		throw last;
	}

	private static boolean isACaseFailure(Throwable failure) {
		return (failure instanceof Exception || failure instanceof AssertionError)
				&& !(failure instanceof TestAbortedException);
	}

	/// The tear-down of the attempt that failed, then the set-up and the case, in the order JUnit runs them.
	private static void runAgain(ExtensionContext context) {
		var instance = context.getRequiredTestInstance();
		var type = context.getRequiredTestClass();
		AnnotationSupport.findAnnotatedMethods(type, AfterEach.class, HierarchyTraversalMode.BOTTOM_UP)
				.forEach(method -> invoke(method, instance));
		AnnotationSupport.findAnnotatedMethods(type, BeforeEach.class, HierarchyTraversalMode.TOP_DOWN)
				.forEach(method -> invoke(method, instance));
		invoke(context.getRequiredTestMethod(), instance);
	}

	private static void invoke(Method method, Object instance) {
		ReflectionSupport.invokeMethod(method, instance);
	}

	/// Every case that was run again, in the order they ran.
	List<Rerun> reruns() {
		return List.copyOf(reruns);
	}

	/// The rerun of the case named `name`, when it was run again.
	Optional<Rerun> rerunOf(String name) {
		return reruns.stream().filter(rerun -> rerun.name().equals(name)).findFirst();
	}

	/// A report's section on the cases that were run again, with what a rerun keeps; nothing when none was.
	static String section(List<Rerun> reruns) {
		if (reruns.isEmpty()) {
			return "";
		}
		return "\nCases run again (a failed case is run again, up to twice, and passes the run when a rerun passes; "
				+ "chat ADR 0025):\n" + reruns.stream().map(rerun -> "- " + rerun.line() + "\n")
						.reduce("", String::concat) + KEPT + "\n";
	}

	@Override
	public void afterAll(ExtensionContext context) {
		if (file == null) {
			return;
		}
		var text = reruns.isEmpty() ? "No case was run again.\n" : section(reruns()).stripLeading();
		System.out.println(text);
		try {
			Files.createDirectories(file.getParent());
			Files.writeString(file, text);
		}
		catch (IOException ex) {
			throw new UncheckedIOException(ex);
		}
	}

}
