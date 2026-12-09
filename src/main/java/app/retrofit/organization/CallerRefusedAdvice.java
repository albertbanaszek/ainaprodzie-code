package app.retrofit.organization;

import org.slf4j.Logger;
import org.slf4j.LoggerFactory;
import org.slf4j.event.Level;
import org.springframework.core.Ordered;
import org.springframework.core.annotation.Order;
import org.springframework.http.HttpStatus;
import org.springframework.http.ProblemDetail;
import org.springframework.http.ResponseEntity;
import org.springframework.web.bind.annotation.ExceptionHandler;
import org.springframework.web.bind.annotation.RestControllerAdvice;

import jakarta.servlet.http.HttpServletRequest;

import app.retrofit.auth.AuthProblems;
import app.retrofit.platform.RefusalLog;

/// Answers [CallerLookup.CallerRefused] over HTTP as `EnabledUserFilter` answers the same user a request earlier: the
/// same 401 `auth/unauthenticated` body, and the session ended, so re-enabling the account does not revive it. Ordered
/// ahead of `ProblemDetailAdvice`, whose catch-all would otherwise answer 500.
@RestControllerAdvice
@Order(Ordered.HIGHEST_PRECEDENCE)
class CallerRefusedAdvice {

	private static final Logger log = LoggerFactory.getLogger(CallerRefusedAdvice.class);

	@ExceptionHandler(CallerLookup.CallerRefused.class)
	ResponseEntity<ProblemDetail> callerRefused(CallerLookup.CallerRefused ex, HttpServletRequest request) {
		var session = request.getSession(false);
		if (session != null) {
			session.invalidate();
			log.info("Signed-in user {} is disabled or removed: session invalidated", ex.userId());
		}
		var body = AuthProblems.unauthenticated().getBody();
		RefusalLog.log(log, Level.WARN, request, body);
		return ResponseEntity.status(HttpStatus.UNAUTHORIZED).body(body);
	}

}
