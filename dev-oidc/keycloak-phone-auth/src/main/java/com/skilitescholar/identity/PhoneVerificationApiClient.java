package com.skilitescholar.identity;

import com.fasterxml.jackson.databind.JsonNode;
import org.jboss.logging.Logger;
import org.keycloak.util.JsonSerialization;

import java.net.URI;
import java.net.URLEncoder;
import java.net.http.HttpClient;
import java.net.http.HttpRequest;
import java.net.http.HttpResponse;
import java.nio.charset.StandardCharsets;
import java.time.Duration;
import java.util.LinkedHashMap;
import java.util.Map;

/**
 * Server-to-server HTTP client invoking SkiliteScholar.Cloud.Api phone verification and
 * Cloud Authenticator (TOTP) endpoints.
 * Keeps all OTP/TOTP secrets, hashing, cooldowns, rate limiting, and replay protection server-side.
 */
final class PhoneVerificationApiClient {

    private static final Logger LOG = Logger.getLogger(PhoneVerificationApiClient.class);

    private static final HttpClient HTTP = HttpClient.newBuilder()
            .connectTimeout(Duration.ofSeconds(10))
            .build();

    record StartResult(
            boolean succeeded,
            String challengeId,
            String normalizedPhoneNumber,
            String maskedPhoneNumber,
            int expiresInSeconds,
            int resendCooldownSeconds,
            String errorCode,
            String errorMessage) {}

    record VerifyResult(
            boolean succeeded,
            String normalizedPhoneNumber,
            boolean phoneVerified,
            int remainingAttempts,
            String errorCode,
            String errorMessage) {}

    record CloudTotpStatusResult(
            boolean hasActiveAuthenticator,
            String normalizedPhoneNumber,
            boolean isLockedOut,
            int lockoutRemainingSeconds) {}

    record BeginTotpEnrollResult(
            boolean succeeded,
            String credentialId,
            String normalizedPhoneNumber,
            String manualSetupKey,
            String otpAuthUri,
            String qrCodeDataUri,
            String issuer,
            String errorCode,
            String errorMessage) {}

    record ConfirmTotpEnrollResult(
            boolean succeeded,
            String normalizedPhoneNumber,
            String errorCode,
            String errorMessage) {}

    record VerifyTotpResult(
            boolean succeeded,
            String normalizedPhoneNumber,
            boolean authenticatedWithCloudTotp,
            int remainingAttempts,
            int lockoutRemainingSeconds,
            String errorCode,
            String errorMessage) {}

    private final String baseUrl;
    private final String internalSecret;

    PhoneVerificationApiClient(String baseUrl, String internalSecret) {
        this.baseUrl = baseUrl.endsWith("/") ? baseUrl.substring(0, baseUrl.length() - 1) : baseUrl;
        this.internalSecret = internalSecret;
    }

    StartResult startChallenge(String phoneNumber, String defaultCountryCode, int purposeEnumValue, String clientContext) {
        try {
            Map<String, Object> payload = new LinkedHashMap<>();
            payload.put("phoneNumber", phoneNumber);
            payload.put("defaultCountryDialCode", defaultCountryCode == null || defaultCountryCode.isBlank() ? "+233" : defaultCountryCode);
            payload.put("purpose", purposeEnumValue);
            if (clientContext != null && !clientContext.isBlank()) {
                payload.put("clientContextKey", clientContext);
            }

            JsonNode root = postJson("/api/v1/auth/phone-verification/start", payload);
            if (root == null) {
                return new StartResult(false, null, null, null, 0, 0, "SERVICE_UNAVAILABLE",
                        "Phone verification service is temporarily unavailable. Please try again.");
            }

            return new StartResult(
                    root.path("succeeded").asBoolean(false),
                    textOrNull(root, "challengeId"),
                    textOrNull(root, "normalizedPhoneNumber"),
                    textOrNull(root, "maskedPhoneNumber"),
                    root.path("expiresInSeconds").asInt(300),
                    root.path("resendCooldownSeconds").asInt(60),
                    textOrNull(root, "errorCode"),
                    textOrNull(root, "errorMessage"));
        } catch (Exception ex) {
            LOG.warnf(ex, "Failed to call Cloud API phone verification start endpoint at %s", baseUrl);
            return new StartResult(false, null, null, null, 0, 0, "SERVICE_UNREACHABLE",
                    "Could not reach the verification service. Ensure Skilite Cloud services are running and try again.");
        }
    }

    VerifyResult verifyCode(String challengeId, String phoneNumber, String code) {
        try {
            Map<String, Object> payload = new LinkedHashMap<>();
            payload.put("challengeId", challengeId);
            payload.put("phoneNumber", phoneNumber);
            payload.put("code", code);

            JsonNode root = postJson("/api/v1/auth/phone-verification/verify", payload);
            if (root == null) {
                return new VerifyResult(false, phoneNumber, false, 0, "SERVICE_UNAVAILABLE",
                        "Verification service is temporarily unavailable. Please try again.");
            }

            return new VerifyResult(
                    root.path("succeeded").asBoolean(false),
                    textOrNull(root, "normalizedPhoneNumber"),
                    root.path("phoneVerified").asBoolean(false),
                    root.path("remainingAttempts").asInt(0),
                    textOrNull(root, "errorCode"),
                    textOrNull(root, "errorMessage"));
        } catch (Exception ex) {
            LOG.warnf(ex, "Failed to call Cloud API phone verification verify endpoint at %s", baseUrl);
            return new VerifyResult(false, phoneNumber, false, 0, "SERVICE_UNREACHABLE",
                    "Could not reach the verification service. Please try again.");
        }
    }

    CloudTotpStatusResult getCloudTotpStatus(String phoneNumber) {
        try {
            String encoded = URLEncoder.encode(phoneNumber, StandardCharsets.UTF_8);
            HttpRequest request = HttpRequest.newBuilder()
                    .uri(URI.create(baseUrl + "/api/v1/auth/cloud-authenticator/status?phone=" + encoded))
                    .timeout(Duration.ofSeconds(10))
                    .header("X-Skilite-Internal-Auth", internalSecret)
                    .GET()
                    .build();

            HttpResponse<String> response = HTTP.send(request, HttpResponse.BodyHandlers.ofString());
            if (response.statusCode() < 200 || response.statusCode() >= 300 || response.body() == null || response.body().isBlank()) {
                return new CloudTotpStatusResult(false, null, false, 0);
            }

            JsonNode root = JsonSerialization.mapper.readTree(response.body());
            return new CloudTotpStatusResult(
                    root.path("hasActiveAuthenticator").asBoolean(false),
                    textOrNull(root, "normalizedPhoneNumber"),
                    root.path("isLockedOut").asBoolean(false),
                    root.path("lockoutRemainingSeconds").asInt(0));
        } catch (Exception ex) {
            LOG.warnf(ex, "Failed to query Cloud Authenticator status at %s", baseUrl);
            return new CloudTotpStatusResult(false, null, false, 0);
        }
    }

    BeginTotpEnrollResult beginCloudTotpEnrollment(String phoneNumber, String verifiedChallengeId, String externalSubjectId) {
        try {
            Map<String, Object> payload = new LinkedHashMap<>();
            payload.put("phoneNumber", phoneNumber);
            payload.put("verifiedPhoneChallengeId", verifiedChallengeId);
            if (externalSubjectId != null && !externalSubjectId.isBlank()) {
                payload.put("externalSubjectId", externalSubjectId);
            }

            JsonNode root = postJson("/api/v1/auth/cloud-authenticator/enroll/start", payload);
            if (root == null) {
                return new BeginTotpEnrollResult(false, null, phoneNumber, null, null, null, null,
                        "SERVICE_UNAVAILABLE", "Cloud authenticator setup is temporarily unavailable.");
            }

            return new BeginTotpEnrollResult(
                    root.path("succeeded").asBoolean(false),
                    textOrNull(root, "credentialId"),
                    textOrNull(root, "normalizedPhoneNumber"),
                    textOrNull(root, "manualSetupKey"),
                    textOrNull(root, "otpAuthUri"),
                    textOrNull(root, "qrCodeDataUri"),
                    textOrNull(root, "issuer"),
                    textOrNull(root, "errorCode"),
                    textOrNull(root, "errorMessage"));
        } catch (Exception ex) {
            LOG.warnf(ex, "Failed to start Cloud Authenticator enrollment at %s", baseUrl);
            return new BeginTotpEnrollResult(false, null, phoneNumber, null, null, null, null,
                    "SERVICE_UNREACHABLE", "Could not reach Skilite Cloud to start authenticator enrollment.");
        }
    }

    ConfirmTotpEnrollResult confirmCloudTotpEnrollment(String phoneNumber, String credentialId, String code) {
        try {
            Map<String, Object> payload = new LinkedHashMap<>();
            payload.put("phoneNumber", phoneNumber);
            payload.put("credentialId", credentialId);
            payload.put("code", code);

            JsonNode root = postJson("/api/v1/auth/cloud-authenticator/enroll/confirm", payload);
            if (root == null) {
                return new ConfirmTotpEnrollResult(false, phoneNumber, "SERVICE_UNAVAILABLE",
                        "Could not confirm authenticator setup right now.");
            }

            return new ConfirmTotpEnrollResult(
                    root.path("succeeded").asBoolean(false),
                    textOrNull(root, "normalizedPhoneNumber"),
                    textOrNull(root, "errorCode"),
                    textOrNull(root, "errorMessage"));
        } catch (Exception ex) {
            LOG.warnf(ex, "Failed to confirm Cloud Authenticator enrollment at %s", baseUrl);
            return new ConfirmTotpEnrollResult(false, phoneNumber, "SERVICE_UNREACHABLE",
                    "Could not reach Skilite Cloud to confirm authenticator setup.");
        }
    }

    VerifyTotpResult verifyCloudTotp(String phoneNumber, String code) {
        try {
            Map<String, Object> payload = new LinkedHashMap<>();
            payload.put("phoneNumber", phoneNumber);
            payload.put("code", code);

            JsonNode root = postJson("/api/v1/auth/cloud-authenticator/verify", payload);
            if (root == null) {
                return new VerifyTotpResult(false, phoneNumber, false, 0, 0, "SERVICE_UNAVAILABLE",
                        "Cloud authenticator verification is temporarily unavailable.");
            }

            return new VerifyTotpResult(
                    root.path("succeeded").asBoolean(false),
                    textOrNull(root, "normalizedPhoneNumber"),
                    root.path("authenticatedWithCloudTotp").asBoolean(false),
                    root.path("remainingAttempts").asInt(0),
                    root.path("lockoutRemainingSeconds").asInt(0),
                    textOrNull(root, "errorCode"),
                    textOrNull(root, "errorMessage"));
        } catch (Exception ex) {
            LOG.warnf(ex, "Failed to verify Cloud Authenticator code at %s", baseUrl);
            return new VerifyTotpResult(false, phoneNumber, false, 0, 0, "SERVICE_UNREACHABLE",
                    "Could not reach Skilite Cloud to verify your authenticator code.");
        }
    }

    private JsonNode postJson(String path, Map<String, Object> payload) throws Exception {
        String json = JsonSerialization.writeValueAsString(payload);
        HttpRequest request = HttpRequest.newBuilder()
                .uri(URI.create(baseUrl + path))
                .timeout(Duration.ofSeconds(15))
                .header("Content-Type", "application/json")
                .header("X-Skilite-Internal-Auth", internalSecret)
                .POST(HttpRequest.BodyPublishers.ofString(json))
                .build();

        HttpResponse<String> response = HTTP.send(request, HttpResponse.BodyHandlers.ofString());
        if (response.body() == null || response.body().isBlank()) {
            return null;
        }
        return JsonSerialization.mapper.readTree(response.body());
    }

    private static String textOrNull(JsonNode node, String field) {
        JsonNode child = node.get(field);
        return child == null || child.isNull() ? null : child.asText();
    }
}
