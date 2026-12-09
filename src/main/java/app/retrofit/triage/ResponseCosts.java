package app.retrofit.triage;

import java.math.BigDecimal;
import java.util.Map;
import java.util.concurrent.ConcurrentHashMap;

import org.jspecify.annotations.Nullable;

import okhttp3.Interceptor;

/// What LiteLLM charged for each of triage's model calls, read from the `x-litellm-response-cost` header of its
/// response, so the price lives in LiteLLM alone (triage ADR 0006), and the provider model that answered, read from its
/// `x-litellm-model-name` header, because a fallback's answer no longer names the alias that was asked.
///
/// Spring AI reads only the rate-limit headers of a response, so an interceptor on the model client's HTTP client reads
/// these. The client is the app's one client, which the chat calls too: triage marks its calls with a header naming
/// the call, which never leaves the app, and the interceptor keeps the cost and the provider model under that name
/// until the caller takes them.
final class ResponseCosts {

	static final String CALL_HEADER = "x-retrofit-triage-call";

	static final String COST_HEADER = "x-litellm-response-cost";

	static final String PROVIDER_MODEL_HEADER = "x-litellm-model-name";

	private final Map<String, BigDecimal> costs = new ConcurrentHashMap<>();

	private final Map<String, String> providerModels = new ConcurrentHashMap<>();

	Interceptor interceptor() {
		return chain -> {
			var request = chain.request();
			var call = request.header(CALL_HEADER);
			if (call == null) {
				return chain.proceed(request);
			}
			var response = chain.proceed(request.newBuilder().removeHeader(CALL_HEADER).build());
			var cost = cost(response.header(COST_HEADER));
			if (cost != null) {
				costs.put(call, cost);
			}
			var providerModel = response.isSuccessful() ? response.header(PROVIDER_MODEL_HEADER) : null;
			if (providerModel != null && !providerModel.isBlank()) {
				providerModels.put(call, providerModel.strip());
			}
			return response;
		};
	}

	/// The cost of the call marked `call`, once; `null` when LiteLLM reported none, as for a model it has no price
	/// for, or when the call never got an answer.
	@Nullable BigDecimal take(String call) {
		return costs.remove(call);
	}

	/// The provider model that answered the call marked `call`, once; `null` when the answer named none, or when the
	/// call never got an answer.
	@Nullable String takeProviderModel(String call) {
		return providerModels.remove(call);
	}

	private static @Nullable BigDecimal cost(@Nullable String header) {
		if (header == null) {
			return null;
		}
		try {
			var cost = new BigDecimal(header.strip());
			return cost.signum() < 0 ? null : cost;
		}
		catch (NumberFormatException ex) {
			return null;
		}
	}

}
