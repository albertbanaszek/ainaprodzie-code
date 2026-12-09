package app.retrofit.organization;

import static org.assertj.core.api.Assertions.assertThat;
import static org.assertj.core.api.Assertions.assertThatExceptionOfType;
import static org.mockito.Mockito.doAnswer;

import java.util.Map;
import java.util.UUID;
import java.util.concurrent.CompletableFuture;

import org.assertj.core.api.ThrowableAssert.ThrowingCallable;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.api.extension.ExtendWith;
import org.springframework.beans.factory.annotation.Autowired;
import org.springframework.boot.test.system.CapturedOutput;
import org.springframework.boot.test.system.OutputCaptureExtension;
import org.springframework.core.ParameterizedTypeReference;
import org.springframework.http.HttpHeaders;
import org.springframework.http.HttpStatus;
import org.springframework.http.ResponseEntity;
import org.springframework.security.crypto.password.PasswordEncoder;

import app.retrofit.RandomPortContext;
import app.retrofit.TestOrganizations;
import app.retrofit.TestUsers;
import app.retrofit.auth.Role;

/// [CallerLookup#current(UUID)]: who the signed-in user is, read fresh from `app_user`, for a caller without a request
/// and, over HTTP, for a session whose user is gone by the time an operation looks them up.
@ExtendWith(OutputCaptureExtension.class)
class CallerLookupTests extends RandomPortContext {

	private static final ParameterizedTypeReference<Map<String, Object>> JSON_OBJECT = new ParameterizedTypeReference<>() {
	};

	@Autowired
	PasswordEncoder passwordEncoder;

	TestUsers users;

	TestOrganizations organizations;

	@BeforeEach
	void setUp() {
		users = new TestUsers(jdbc, passwordEncoder);
		organizations = new TestOrganizations(jdbc);
	}

	@Test
	void customerIsResolvedWithTheirOrganization() {
		var organization = organizations.createOrganization("Caller-", 60);
		var customer = users.create(Role.USER);
		organizations.moveCustomer(customer.id(), organization);

		assertThat(callers.current(customer.id())).isEqualTo(new Caller.Customer(customer.id(), organization));
	}

	@Test
	void supportUserIsResolvedAsSupport() {
		var support = users.create(Role.SUPPORT);

		assertThat(callers.current(support.id())).isEqualTo(new Caller.Support(support.id()));
	}

	@Test
	void disabledUserIsRefusedWithTheirId() {
		var disabled = users.create(Role.USER);
		users.disable(disabled.id());

		assertRefused(() -> callers.current(disabled.id()), disabled.id());
	}

	@Test
	void unknownUserIsRefusedWithTheirId() {
		var unknown = UUID.randomUUID();

		assertRefused(() -> callers.current(unknown), unknown);
	}

	/// The race `EnabledUserFilter` cannot close: the account is disabled after the filter admitted the request and
	/// before the operation looks its caller up.
	@Test
	void aCallerDisabledMidRequestGetsTheSessionRefusalAndLosesTheSession(CapturedOutput output) {
		var customer = users.create(Role.USER);
		var session = login(customer.email(), customer.password());
		doAnswer(lookup -> {
			// Another connection commits it, as an administrator's request would, outside the request's transaction.
			CompletableFuture.runAsync(() -> users.disable(customer.id())).join();
			return lookup.callRealMethod();
		}).when(callers).current(customer.id());

		var refused = tickets(session);

		assertThat(refused.getStatusCode()).isEqualTo(HttpStatus.UNAUTHORIZED);
		assertThat(output).contains("GET /api/tickets -> 401 https://retrofit.app/problems/auth/unauthenticated "
				+ "principal=" + customer.id());

		users.enable(customer.id());

		var withoutSession = tickets(session);
		assertThat(withoutSession.getStatusCode()).isEqualTo(HttpStatus.UNAUTHORIZED);
		assertThat(refused.getBody()).isEqualTo(withoutSession.getBody());
	}

	private ResponseEntity<Map<String, Object>> tickets(String session) {
		return http().get().uri("/api/tickets")
				.header(HttpHeaders.COOKIE, "SESSION=" + session)
				.retrieve()
				.toEntity(JSON_OBJECT);
	}

	/// A caller without a request, such as triage, learns which id was refused, in words about users, not logins.
	private static void assertRefused(ThrowingCallable lookup, UUID userId) {
		assertThatExceptionOfType(CallerLookup.CallerRefused.class).isThrownBy(lookup).satisfies(refusal -> {
			assertThat(refusal.userId()).isEqualTo(userId);
			assertThat(refusal).hasMessage("No enabled user " + userId);
		});
	}

}
