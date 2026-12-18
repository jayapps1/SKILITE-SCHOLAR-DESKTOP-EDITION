package com.skilitescholar.identity;

import jakarta.ws.rs.core.MultivaluedMap;
import jakarta.ws.rs.core.Response;
import org.jboss.logging.Logger;
import org.keycloak.authentication.AuthenticationFlowContext;
import org.keycloak.authentication.Authenticator;
import org.keycloak.forms.login.LoginFormsProvider;
import org.keycloak.models.AuthenticatorConfigModel;
import org.keycloak.models.KeycloakSession;
import org.keycloak.models.RealmModel;
import org.keycloak.models.UserModel;
import org.keycloak.sessions.AuthenticationSessionModel;

import java.time.Instant;
import java.util.List;
import java.util.Map;
import java.util.UUID;

/**
 * Standards-compliant Keycloak 26 passwordless authenticator supporting both:
 * 1. Phone Ownership Verification (Server-controlled SMS OTP)
 * 2. Cloud Authenticator Verification ("Use authenticator app" — server-managed RFC 6238 TOTP)
 * 3. Secure Cloud Authenticator Enrollment (QR code + manual Base32 key, gated by fresh online phone verification)
 * 4. Account Recovery via verified phone, Device Linking Confirmation, Optional Profile Completion, and Legacy Email fallback.
 *
 * Local desktop TOTP secrets are NEVER accepted, uploaded, or synchronized here.
 */
public final class SkilitePhoneOtpAuthenticator implements Authenticator {

    private static final Logger LOG = Logger.getLogger(SkilitePhoneOtpAuthenticator.class);

    static final String CONFIG_CLOUD_API_URL = "cloudApiBaseUrl";
    static final String CONFIG_INTERNAL_SECRET = "internalAuthSecret";

    private static final String NOTE_STEP = "skilite_step";
    private static final String NOTE_MODE = "skilite_mode";
    private static final String NOTE_PHONE = "skilite_phone";
    private static final String NOTE_MASKED_PHONE = "skilite_masked_phone";
    private static final String NOTE_COUNTRY = "skilite_country";
    private static final String NOTE_CHALLENGE_ID = "skilite_challenge_id";
    private static final String NOTE_VERIFIED_CHALLENGE_ID = "skilite_verified_challenge_id";
    private static final String NOTE_COOLDOWN = "skilite_cooldown";
    private static final String NOTE_VERIFIED_USER_ID = "skilite_verified_user_id";
    private static final String NOTE_IS_NEW_ACCOUNT = "skilite_is_new_account";
    private static final String NOTE_TOTP_CRED_ID = "skilite_totp_cred_id";
    private static final String NOTE_TOTP_MANUAL_KEY = "skilite_totp_manual_key";
    private static final String NOTE_TOTP_QR_URI = "skilite_totp_qr_uri";
    private static final String NOTE_AUTH_METHOD = "skilite_auth_method";

    private static final String STEP_PHONE = "phone";
    private static final String STEP_VERIFY = "verify";
    private static final String STEP_CLOUD_TOTP_VERIFY = "cloud_totp_verify";
    private static final String STEP_CLOUD_TOTP_ENROLL = "cloud_totp_enroll";
    private static final String STEP_LINK_CONFIRM = "link_confirm";
    private static final String STEP_PROFILE = "profile";

    private static final String MODE_SIGNIN = "signin";
    private static final String MODE_REGISTER = "register";
    private static final String MODE_RECOVERY = "recovery";

    @Override
    public void authenticate(AuthenticationFlowContext context) {
        AuthenticationSessionModel authSession = context.getAuthenticationSession();

        // Prefill phone number from OIDC login_hint (supplied only with explicit user consent from Desktop)
        String loginHint = authSession.getClientNote("login_hint");
        if (loginHint != null && !loginHint.isBlank() && isBlank(authSession.getAuthNote(NOTE_PHONE))) {
            String trimmed = loginHint.trim();
            if (trimmed.startsWith("+") || trimmed.matches("^[0-9\\s\\-()]{7,18}$")) {
                authSession.setAuthNote(NOTE_PHONE, trimmed);
                authSession.setAuthNote(NOTE_COUNTRY, detectCountryCode(trimmed));
            }
        }

        String requestedMode = firstNonBlank(
                context.getHttpRequest().getUri().getQueryParameters().getFirst("skilite_mode"),
                authSession.getAuthNote(NOTE_MODE),
                MODE_SIGNIN);
        if (!MODE_REGISTER.equals(requestedMode) && !MODE_RECOVERY.equals(requestedMode)) {
            requestedMode = MODE_SIGNIN;
        }
        authSession.setAuthNote(NOTE_MODE, requestedMode);
        authSession.setAuthNote(NOTE_STEP, STEP_PHONE);

        renderPhoneEntry(context, requestedMode, null, null);
    }

    @Override
    public void action(AuthenticationFlowContext context) {
        MultivaluedMap<String, String> formData = context.getHttpRequest().getDecodedFormParameters();
        AuthenticationSessionModel authSession = context.getAuthenticationSession();
        String actionType = firstNonBlank(formData.getFirst("skiliteAction"), "submit");

        if ("legacy_login".equals(actionType)) {
            context.attempted();
            return;
        }
        if ("switch_signin".equals(actionType)) {
            authSession.setAuthNote(NOTE_MODE, MODE_SIGNIN);
            authSession.setAuthNote(NOTE_STEP, STEP_PHONE);
            renderPhoneEntry(context, MODE_SIGNIN, null, null);
            return;
        }
        if ("switch_register".equals(actionType)) {
            authSession.setAuthNote(NOTE_MODE, MODE_REGISTER);
            authSession.setAuthNote(NOTE_STEP, STEP_PHONE);
            renderPhoneEntry(context, MODE_REGISTER, null, null);
            return;
        }
        if ("switch_recovery".equals(actionType) || "switch_sms_recovery".equals(actionType)) {
            authSession.setAuthNote(NOTE_MODE, MODE_RECOVERY);
            authSession.setAuthNote(NOTE_STEP, STEP_PHONE);
            renderPhoneEntry(context, MODE_RECOVERY, null,
                    "Verify your phone number with an SMS code to recover access without your authenticator app.");
            return;
        }
        if ("change_phone".equals(actionType)) {
            authSession.setAuthNote(NOTE_STEP, STEP_PHONE);
            String mode = firstNonBlank(authSession.getAuthNote(NOTE_MODE), MODE_SIGNIN);
            renderPhoneEntry(context, mode, null, null);
            return;
        }

        String step = firstNonBlank(authSession.getAuthNote(NOTE_STEP), STEP_PHONE);

        if (STEP_PHONE.equals(step)) {
            if ("use_authenticator".equals(actionType)) {
                handleUseCloudAuthenticatorStart(context, formData);
            } else {
                handlePhoneSubmit(context, formData);
            }
            return;
        }

        if (STEP_VERIFY.equals(step)) {
            if ("resend_code".equals(actionType)) {
                handleResendCode(context);
            } else {
                handleVerifyCodeSubmit(context, formData);
            }
            return;
        }

        if (STEP_CLOUD_TOTP_VERIFY.equals(step)) {
            handleCloudTotpVerifySubmit(context, formData);
            return;
        }

        if (STEP_CLOUD_TOTP_ENROLL.equals(step)) {
            if ("skip_totp_enroll".equals(actionType)) {
                authSession.setAuthNote(NOTE_STEP, STEP_LINK_CONFIRM);
                UserModel user = resolveVerifiedUser(context);
                if (user != null) {
                    renderLinkConfirm(context, user, "You can enroll a Cloud Authenticator anytime during future sign-ins.");
                } else {
                    renderPhoneEntry(context, MODE_SIGNIN, "Your sign-in session expired. Please sign in again.", null);
                }
            } else {
                handleCloudTotpEnrollConfirm(context, formData);
            }
            return;
        }

        if (STEP_LINK_CONFIRM.equals(step)) {
            if ("open_profile".equals(actionType)) {
                authSession.setAuthNote(NOTE_STEP, STEP_PROFILE);
                renderProfileCompletion(context, null);
            } else if ("start_totp_enroll".equals(actionType)) {
                handleBeginCloudTotpEnrollment(context);
            } else {
                completeAuthentication(context);
            }
            return;
        }

        if (STEP_PROFILE.equals(step)) {
            handleProfileCompletion(context, formData, "skip_profile".equals(actionType));
            return;
        }

        renderPhoneEntry(context, MODE_SIGNIN, "Your sign-in session expired. Please enter your phone number again.", null);
    }

    private void handleUseCloudAuthenticatorStart(AuthenticationFlowContext context, MultivaluedMap<String, String> formData) {
        AuthenticationSessionModel authSession = context.getAuthenticationSession();
        String countryCode = firstNonBlank(formData.getFirst("countryCode"), "+233");
        String rawPhone = firstNonBlank(formData.getFirst("phoneNumber"), authSession.getAuthNote(NOTE_PHONE), "");
        authSession.setAuthNote(NOTE_COUNTRY, countryCode);
        authSession.setAuthNote(NOTE_PHONE, rawPhone);

        if (rawPhone.isBlank()) {
            renderPhoneEntry(context, MODE_SIGNIN, "Enter your phone number first, then select Use authenticator app.", null);
            return;
        }

        String candidatePhone = combineCountryAndPhone(countryCode, rawPhone);
        PhoneVerificationApiClient api = createApiClient(context);
        PhoneVerificationApiClient.CloudTotpStatusResult status = api.getCloudTotpStatus(candidatePhone);

        if (!status.hasActiveAuthenticator() || isBlank(status.normalizedPhoneNumber())) {
            renderPhoneEntry(context, MODE_SIGNIN,
                    null,
                    "No Skilite Cloud authenticator app is enrolled for this number yet. Sign in once with an SMS verification code to set up your Cloud Authenticator.");
            return;
        }

        String normalizedPhone = status.normalizedPhoneNumber();
        authSession.setAuthNote(NOTE_PHONE, normalizedPhone);
        authSession.setAuthNote(NOTE_MASKED_PHONE, maskPhone(normalizedPhone));

        if (status.isLockedOut()) {
            renderPhoneEntry(context, MODE_SIGNIN,
                    "Your Cloud Authenticator is temporarily locked after too many failed attempts. You can sign in using a phone SMS code instead.",
                    null);
            return;
        }

        // Verify the Keycloak account exists before showing the Cloud Authenticator code prompt (no SMS sent!)
        List<UserModel> matches = context.getSession().users()
                .searchForUserByUserAttributeStream(context.getRealm(), "phone_number", normalizedPhone)
                .toList();
        if (matches.size() != 1 || !matches.get(0).isEnabled()) {
            renderPhoneEntry(context, MODE_SIGNIN,
                    "We could not verify an active cloud account for this phone number. Sign in using an SMS verification code instead.",
                    null);
            return;
        }

        authSession.setAuthNote(NOTE_STEP, STEP_CLOUD_TOTP_VERIFY);
        renderCloudTotpVerifyScreen(context, null,
                "Open your Skilite Cloud entry in Google Authenticator, Microsoft Authenticator, or a compatible TOTP app.");
    }

    private void handleCloudTotpVerifySubmit(AuthenticationFlowContext context, MultivaluedMap<String, String> formData) {
        AuthenticationSessionModel authSession = context.getAuthenticationSession();
        String phone = authSession.getAuthNote(NOTE_PHONE);
        String code = firstNonBlank(formData.getFirst("verificationCode"), "").replaceAll("[^0-9]", "");

        if (isBlank(phone)) {
            authSession.setAuthNote(NOTE_STEP, STEP_PHONE);
            renderPhoneEntry(context, MODE_SIGNIN, "Your sign-in session expired. Enter your phone number again.", null);
            return;
        }

        if (code.length() != 6) {
            renderCloudTotpVerifyScreen(context, "Enter all 6 digits from your Cloud Authenticator app.", null);
            return;
        }

        PhoneVerificationApiClient api = createApiClient(context);
        PhoneVerificationApiClient.VerifyTotpResult result = api.verifyCloudTotp(phone, code);
        if (!result.succeeded() || !result.authenticatedWithCloudTotp()) {
            renderCloudTotpVerifyScreen(context,
                    firstNonBlank(result.errorMessage(), "Incorrect or expired authenticator code."),
                    null);
            return;
        }

        String normalizedPhone = firstNonBlank(result.normalizedPhoneNumber(), phone);
        List<UserModel> matches = context.getSession().users()
                .searchForUserByUserAttributeStream(context.getRealm(), "phone_number", normalizedPhone)
                .toList();
        if (matches.size() != 1 || !matches.get(0).isEnabled()) {
            renderPhoneEntry(context, MODE_SIGNIN, "Account is unavailable. Please contact support.", null);
            return;
        }

        UserModel user = matches.get(0);
        authSession.setAuthNote(NOTE_VERIFIED_USER_ID, user.getId());
        authSession.setAuthNote(NOTE_IS_NEW_ACCOUNT, "false");
        authSession.setAuthNote(NOTE_AUTH_METHOD, "cloud_totp");
        authSession.setAuthNote(NOTE_STEP, STEP_LINK_CONFIRM);

        renderLinkConfirm(context, user, "Verified with your Skilite Cloud Authenticator app (no SMS required).");
    }

    private void handleBeginCloudTotpEnrollment(AuthenticationFlowContext context) {
        AuthenticationSessionModel authSession = context.getAuthenticationSession();
        UserModel user = resolveVerifiedUser(context);
        String phone = user != null ? firstNonBlank(user.getFirstAttribute("phone_number"), authSession.getAuthNote(NOTE_PHONE), "") : "";
        String verifiedChallengeId = authSession.getAuthNote(NOTE_VERIFIED_CHALLENGE_ID);

        if (user == null || isBlank(phone) || isBlank(verifiedChallengeId)) {
            renderPhoneEntry(context, MODE_SIGNIN,
                    "Fresh online phone verification is required before enrolling a Cloud Authenticator.",
                    null);
            return;
        }

        PhoneVerificationApiClient api = createApiClient(context);
        PhoneVerificationApiClient.BeginTotpEnrollResult started = api.beginCloudTotpEnrollment(phone, verifiedChallengeId, user.getId());
        if (!started.succeeded() || isBlank(started.credentialId())) {
            renderLinkConfirm(context, user,
                    firstNonBlank(started.errorMessage(), "Could not start Cloud Authenticator enrollment right now."));
            return;
        }

        authSession.setAuthNote(NOTE_TOTP_CRED_ID, started.credentialId());
        authSession.setAuthNote(NOTE_TOTP_MANUAL_KEY, started.manualSetupKey());
        authSession.setAuthNote(NOTE_TOTP_QR_URI, started.qrCodeDataUri());
        authSession.setAuthNote(NOTE_STEP, STEP_CLOUD_TOTP_ENROLL);

        renderCloudTotpEnrollScreen(context, null, null);
    }

    private void handleCloudTotpEnrollConfirm(AuthenticationFlowContext context, MultivaluedMap<String, String> formData) {
        AuthenticationSessionModel authSession = context.getAuthenticationSession();
        UserModel user = resolveVerifiedUser(context);
        String phone = user != null ? firstNonBlank(user.getFirstAttribute("phone_number"), authSession.getAuthNote(NOTE_PHONE), "") : "";
        String credId = authSession.getAuthNote(NOTE_TOTP_CRED_ID);
        String code = firstNonBlank(formData.getFirst("verificationCode"), "").replaceAll("[^0-9]", "");

        if (user == null || isBlank(phone) || isBlank(credId)) {
            authSession.setAuthNote(NOTE_STEP, STEP_PHONE);
            renderPhoneEntry(context, MODE_SIGNIN, "Your enrollment session expired. Please sign in again.", null);
            return;
        }

        if (code.length() != 6) {
            renderCloudTotpEnrollScreen(context, "Enter all 6 digits shown in your authenticator app to confirm enrollment.", null);
            return;
        }

        PhoneVerificationApiClient api = createApiClient(context);
        PhoneVerificationApiClient.ConfirmTotpEnrollResult confirmed = api.confirmCloudTotpEnrollment(phone, credId, code);
        if (!confirmed.succeeded()) {
            renderCloudTotpEnrollScreen(context,
                    firstNonBlank(confirmed.errorMessage(), "That 6-digit code did not match. Please try again."),
                    null);
            return;
        }

        user.setSingleAttribute("cloud_totp_enrolled", "true");
        authSession.removeAuthNote(NOTE_TOTP_MANUAL_KEY);
        authSession.removeAuthNote(NOTE_TOTP_QR_URI);
        authSession.setAuthNote(NOTE_STEP, STEP_LINK_CONFIRM);

        renderLinkConfirm(context, user,
                "Cloud Authenticator enrolled! On future sign-ins you can choose \"Use authenticator app\" without requiring SMS.");
    }

    private void handlePhoneSubmit(AuthenticationFlowContext context, MultivaluedMap<String, String> formData) {
        AuthenticationSessionModel authSession = context.getAuthenticationSession();
        String mode = firstNonBlank(formData.getFirst("mode"), authSession.getAuthNote(NOTE_MODE), MODE_SIGNIN);
        authSession.setAuthNote(NOTE_MODE, mode);

        String countryCode = firstNonBlank(formData.getFirst("countryCode"), "+233");
        String rawPhone = firstNonBlank(formData.getFirst("phoneNumber"), "");
        authSession.setAuthNote(NOTE_COUNTRY, countryCode);
        authSession.setAuthNote(NOTE_PHONE, rawPhone);

        if (rawPhone.isBlank()) {
            renderPhoneEntry(context, mode, "Enter your phone number to continue.", null);
            return;
        }

        if (MODE_REGISTER.equals(mode)) {
            String terms = formData.getFirst("acceptTerms");
            if (!"on".equalsIgnoreCase(terms) && !"true".equalsIgnoreCase(terms)) {
                renderPhoneEntry(context, mode, "Please accept the Skilite Cloud terms to create your account.", null);
                return;
            }
        }

        int purpose = MODE_REGISTER.equals(mode) ? 1 : (MODE_RECOVERY.equals(mode) ? 2 : 0);
        PhoneVerificationApiClient api = createApiClient(context);
        PhoneVerificationApiClient.StartResult started = api.startChallenge(
                rawPhone,
                countryCode,
                purpose,
                context.getConnection().getRemoteAddr());

        if (!started.succeeded()) {
            renderPhoneEntry(context, mode,
                    firstNonBlank(started.errorMessage(), "Could not send a verification code. Please check your phone number and try again."),
                    null);
            return;
        }

        authSession.setAuthNote(NOTE_CHALLENGE_ID, started.challengeId());
        authSession.setAuthNote(NOTE_PHONE, started.normalizedPhoneNumber());
        authSession.setAuthNote(NOTE_MASKED_PHONE, started.maskedPhoneNumber());
        authSession.setAuthNote(NOTE_COOLDOWN, String.valueOf(started.resendCooldownSeconds()));
        authSession.setAuthNote(NOTE_STEP, STEP_VERIFY);

        renderVerifyScreen(context, null, "A 6-digit verification code has been sent to " + started.maskedPhoneNumber() + ".");
    }

    private void handleResendCode(AuthenticationFlowContext context) {
        AuthenticationSessionModel authSession = context.getAuthenticationSession();
        String phone = authSession.getAuthNote(NOTE_PHONE);
        String country = firstNonBlank(authSession.getAuthNote(NOTE_COUNTRY), "+233");
        String mode = firstNonBlank(authSession.getAuthNote(NOTE_MODE), MODE_SIGNIN);
        int purpose = MODE_REGISTER.equals(mode) ? 1 : (MODE_RECOVERY.equals(mode) ? 2 : 0);

        PhoneVerificationApiClient api = createApiClient(context);
        PhoneVerificationApiClient.StartResult started = api.startChallenge(
                phone, country, purpose, context.getConnection().getRemoteAddr());

        if (!started.succeeded()) {
            authSession.setAuthNote(NOTE_COOLDOWN, String.valueOf(Math.max(0, started.resendCooldownSeconds())));
            renderVerifyScreen(context,
                    firstNonBlank(started.errorMessage(), "Please wait before requesting another code."),
                    null);
            return;
        }

        authSession.setAuthNote(NOTE_CHALLENGE_ID, started.challengeId());
        authSession.setAuthNote(NOTE_COOLDOWN, String.valueOf(started.resendCooldownSeconds()));
        renderVerifyScreen(context, null, "A new 6-digit verification code has been sent.");
    }

    private void handleVerifyCodeSubmit(AuthenticationFlowContext context, MultivaluedMap<String, String> formData) {
        AuthenticationSessionModel authSession = context.getAuthenticationSession();
        String challengeId = authSession.getAuthNote(NOTE_CHALLENGE_ID);
        String phone = authSession.getAuthNote(NOTE_PHONE);
        String mode = firstNonBlank(authSession.getAuthNote(NOTE_MODE), MODE_SIGNIN);
        String code = firstNonBlank(formData.getFirst("verificationCode"), "").replaceAll("[^0-9]", "");

        if (isBlank(challengeId) || isBlank(phone)) {
            authSession.setAuthNote(NOTE_STEP, STEP_PHONE);
            renderPhoneEntry(context, mode, "Your verification session expired. Please request a new code.", null);
            return;
        }

        if (code.length() != 6) {
            renderVerifyScreen(context, "Enter all 6 digits of your verification code.", null);
            return;
        }

        PhoneVerificationApiClient api = createApiClient(context);
        PhoneVerificationApiClient.VerifyResult verified = api.verifyCode(challengeId, phone, code);
        if (!verified.succeeded() || !verified.phoneVerified()) {
            renderVerifyScreen(context,
                    firstNonBlank(verified.errorMessage(), "Invalid or expired verification code."),
                    null);
            return;
        }

        // Preserve verified challenge ID so user may enroll a Cloud Authenticator with independent online proof
        authSession.setAuthNote(NOTE_VERIFIED_CHALLENGE_ID, challengeId);
        authSession.setAuthNote(NOTE_AUTH_METHOD, "phone_sms");

        String normalizedPhone = firstNonBlank(verified.normalizedPhoneNumber(), phone);
        RealmModel realm = context.getRealm();
        KeycloakSession session = context.getSession();

        List<UserModel> matches = session.users()
                .searchForUserByUserAttributeStream(realm, "phone_number", normalizedPhone)
                .toList();

        if (matches.size() > 1) {
            LOG.errorf("Multiple users found with phone_number=%s; refusing automatic merge.", normalizedPhone);
            renderPhoneEntry(context, MODE_SIGNIN,
                    "Multiple accounts matched this phone number. Please contact support to resolve account ownership.",
                    null);
            return;
        }

        UserModel existingUser = matches.isEmpty() ? null : matches.get(0);

        if (MODE_REGISTER.equals(mode)) {
            if (existingUser != null) {
                authSession.setAuthNote(NOTE_MODE, MODE_SIGNIN);
                authSession.setAuthNote(NOTE_VERIFIED_USER_ID, existingUser.getId());
                authSession.setAuthNote(NOTE_IS_NEW_ACCOUNT, "false");
                authSession.setAuthNote(NOTE_STEP, STEP_LINK_CONFIRM);
                renderLinkConfirm(context, existingUser,
                        "An existing Skilite Cloud account was found for this verified phone number. Confirm below to sign in and link this device.");
                return;
            }

            String internalUsername = "usr_" + UUID.randomUUID().toString().replace("-", "").substring(0, 16);
            UserModel created = session.users().addUser(realm, internalUsername);
            created.setEnabled(true);
            created.setSingleAttribute("phone_number", normalizedPhone);
            created.setSingleAttribute("phone_number_verified", "true");
            created.setSingleAttribute("terms_accepted_utc", Instant.now().toString());
            created.setSingleAttribute("auth_mode", "passwordless_phone");
            applyOptionalConsentedHints(created, authSession);

            authSession.setAuthNote(NOTE_VERIFIED_USER_ID, created.getId());
            authSession.setAuthNote(NOTE_IS_NEW_ACCOUNT, "true");
            authSession.setAuthNote(NOTE_STEP, STEP_LINK_CONFIRM);
            renderLinkConfirm(context, created, "Your passwordless Skilite Cloud account has been created and verified.");
            return;
        }

        if (existingUser == null) {
            authSession.setAuthNote(NOTE_MODE, MODE_REGISTER);
            authSession.setAuthNote(NOTE_STEP, STEP_PHONE);
            renderPhoneEntry(context, MODE_REGISTER,
                    null,
                    "No Skilite Cloud account was found for " + normalizedPhone + ". Accept the terms below to create your passwordless account.");
            return;
        }

        if (!existingUser.isEnabled()) {
            renderPhoneEntry(context, MODE_SIGNIN, "This Skilite Cloud account is currently disabled.", null);
            return;
        }

        existingUser.setSingleAttribute("phone_number_verified", "true");
        authSession.setAuthNote(NOTE_VERIFIED_USER_ID, existingUser.getId());
        authSession.setAuthNote(NOTE_IS_NEW_ACCOUNT, "false");
        authSession.setAuthNote(NOTE_STEP, STEP_LINK_CONFIRM);

        String info = MODE_RECOVERY.equals(mode)
                ? "Phone ownership verified. Confirm below to recover access and link your device."
                : "Phone ownership verified. Confirm below to link your Skilite Cloud account.";
        renderLinkConfirm(context, existingUser, info);
    }

    private void handleProfileCompletion(
            AuthenticationFlowContext context,
            MultivaluedMap<String, String> formData,
            boolean skip) {
        UserModel user = resolveVerifiedUser(context);
        if (user == null) {
            context.getAuthenticationSession().setAuthNote(NOTE_STEP, STEP_PHONE);
            renderPhoneEntry(context, MODE_SIGNIN, "Your sign-in session expired. Please sign in again.", null);
            return;
        }

        if (!skip) {
            String firstName = firstNonBlank(formData.getFirst("firstName"), "").trim();
            String lastName = firstNonBlank(formData.getFirst("lastName"), "").trim();
            String email = firstNonBlank(formData.getFirst("email"), "").trim();

            if (!firstName.isEmpty()) user.setFirstName(firstName);
            if (!lastName.isEmpty()) user.setLastName(lastName);
            if (!email.isEmpty()) {
                if (!email.contains("@")) {
                    renderProfileCompletion(context, "Enter a valid email address or leave it blank for now.");
                    return;
                }
                user.setEmail(email);
            }
        }

        completeAuthentication(context);
    }

    private void completeAuthentication(AuthenticationFlowContext context) {
        UserModel user = resolveVerifiedUser(context);
        if (user == null || !user.isEnabled()) {
            context.getAuthenticationSession().setAuthNote(NOTE_STEP, STEP_PHONE);
            renderPhoneEntry(context, MODE_SIGNIN, "Your session expired. Please sign in again.", null);
            return;
        }

        context.setUser(user);
        context.success();
    }

    private UserModel resolveVerifiedUser(AuthenticationFlowContext context) {
        String userId = context.getAuthenticationSession().getAuthNote(NOTE_VERIFIED_USER_ID);
        return isBlank(userId) ? null : context.getSession().users().getUserById(context.getRealm(), userId);
    }

    private void renderPhoneEntry(AuthenticationFlowContext context, String mode, String errorMessage, String infoMessage) {
        AuthenticationSessionModel authSession = context.getAuthenticationSession();
        String template = switch (mode) {
            case MODE_REGISTER -> "phone-register.ftl";
            case MODE_RECOVERY -> "phone-recovery.ftl";
            default -> "phone-login.ftl";
        };

        String phone = firstNonBlank(authSession.getAuthNote(NOTE_PHONE), "");
        String country = firstNonBlank(authSession.getAuthNote(NOTE_COUNTRY), detectCountryCode(phone));
        String localDigits = stripCountryPrefix(phone, country);

        LoginFormsProvider form = context.form()
                .setAttribute("skiliteMode", mode)
                .setAttribute("countryCode", country)
                .setAttribute("phoneNumber", localDigits)
                .setAttribute("fullPhoneHint", phone)
                .setAttribute("hasPrefilledPhone", !phone.isBlank())
                .setAttribute("isDevRealm", isDevRealm(context.getRealm()));

        if (!isBlank(errorMessage)) form.setError(errorMessage);
        if (!isBlank(infoMessage)) form.setInfo(infoMessage);

        Response response = form.createForm(template);
        context.challenge(response);
    }

    private void renderVerifyScreen(AuthenticationFlowContext context, String errorMessage, String infoMessage) {
        AuthenticationSessionModel authSession = context.getAuthenticationSession();
        String maskedPhone = firstNonBlank(authSession.getAuthNote(NOTE_MASKED_PHONE), authSession.getAuthNote(NOTE_PHONE), "");
        String cooldown = firstNonBlank(authSession.getAuthNote(NOTE_COOLDOWN), "60");
        String mode = firstNonBlank(authSession.getAuthNote(NOTE_MODE), MODE_SIGNIN);

        LoginFormsProvider form = context.form()
                .setAttribute("maskedPhone", maskedPhone)
                .setAttribute("resendCooldown", cooldown)
                .setAttribute("skiliteMode", mode)
                .setAttribute("isDevRealm", isDevRealm(context.getRealm()));

        if (!isBlank(errorMessage)) form.setError(errorMessage);
        if (!isBlank(infoMessage)) form.setInfo(infoMessage);

        context.challenge(form.createForm("phone-verify.ftl"));
    }

    private void renderCloudTotpVerifyScreen(AuthenticationFlowContext context, String errorMessage, String infoMessage) {
        AuthenticationSessionModel authSession = context.getAuthenticationSession();
        String maskedPhone = firstNonBlank(authSession.getAuthNote(NOTE_MASKED_PHONE), authSession.getAuthNote(NOTE_PHONE), "");

        LoginFormsProvider form = context.form()
                .setAttribute("maskedPhone", maskedPhone)
                .setAttribute("isDevRealm", isDevRealm(context.getRealm()));

        if (!isBlank(errorMessage)) form.setError(errorMessage);
        if (!isBlank(infoMessage)) form.setInfo(infoMessage);

        context.challenge(form.createForm("cloud-totp-verify.ftl"));
    }

    private void renderCloudTotpEnrollScreen(AuthenticationFlowContext context, String errorMessage, String infoMessage) {
        AuthenticationSessionModel authSession = context.getAuthenticationSession();
        String phone = firstNonBlank(authSession.getAuthNote(NOTE_PHONE), "");
        String manualKey = firstNonBlank(authSession.getAuthNote(NOTE_TOTP_MANUAL_KEY), "");
        String qrDataUri = firstNonBlank(authSession.getAuthNote(NOTE_TOTP_QR_URI), "");

        LoginFormsProvider form = context.form()
                .setAttribute("verifiedPhone", phone)
                .setAttribute("manualSetupKey", manualKey)
                .setAttribute("qrCodeDataUri", qrDataUri)
                .setAttribute("isDevRealm", isDevRealm(context.getRealm()));

        if (!isBlank(errorMessage)) form.setError(errorMessage);
        if (!isBlank(infoMessage)) form.setInfo(infoMessage);

        context.challenge(form.createForm("cloud-totp-enroll.ftl"));
    }

    private void renderLinkConfirm(AuthenticationFlowContext context, UserModel user, String infoMessage) {
        AuthenticationSessionModel authSession = context.getAuthenticationSession();
        String phone = firstNonBlank(user.getFirstAttribute("phone_number"), authSession.getAuthNote(NOTE_PHONE), "");
        boolean isNew = "true".equalsIgnoreCase(authSession.getAuthNote(NOTE_IS_NEW_ACCOUNT));
        String displayName = buildDisplayName(user);
        String authMethod = firstNonBlank(authSession.getAuthNote(NOTE_AUTH_METHOD), "phone_sms");

        PhoneVerificationApiClient.CloudTotpStatusResult totpStatus = isBlank(phone)
                ? new PhoneVerificationApiClient.CloudTotpStatusResult(false, null, false, 0)
                : createApiClient(context).getCloudTotpStatus(phone);
        boolean hasFreshPhoneProof = !isBlank(authSession.getAuthNote(NOTE_VERIFIED_CHALLENGE_ID));

        LoginFormsProvider form = context.form()
                .setAttribute("verifiedPhone", phone)
                .setAttribute("accountDisplayName", displayName)
                .setAttribute("accountEmail", firstNonBlank(user.getEmail(), ""))
                .setAttribute("isNewAccount", isNew)
                .setAttribute("hasCloudTotp", totpStatus.hasActiveAuthenticator())
                .setAttribute("canEnrollCloudTotp", hasFreshPhoneProof && !totpStatus.hasActiveAuthenticator())
                .setAttribute("authMethodLabel", "cloud_totp".equals(authMethod) ? "Cloud Authenticator App" : "Phone SMS Verification")
                .setAttribute("isDevRealm", isDevRealm(context.getRealm()));

        if (!isBlank(infoMessage)) form.setInfo(infoMessage);

        context.challenge(form.createForm("phone-link-confirm.ftl"));
    }

    private void renderProfileCompletion(AuthenticationFlowContext context, String errorMessage) {
        UserModel user = resolveVerifiedUser(context);

        LoginFormsProvider form = context.form()
                .setAttribute("firstName", user != null ? firstNonBlank(user.getFirstName(), "") : "")
                .setAttribute("lastName", user != null ? firstNonBlank(user.getLastName(), "") : "")
                .setAttribute("email", user != null ? firstNonBlank(user.getEmail(), "") : "")
                .setAttribute("verifiedPhone", user != null ? firstNonBlank(user.getFirstAttribute("phone_number"), "") : "")
                .setAttribute("isDevRealm", isDevRealm(context.getRealm()));

        if (!isBlank(errorMessage)) form.setError(errorMessage);

        context.challenge(form.createForm("phone-profile-complete.ftl"));
    }

    private void applyOptionalConsentedHints(UserModel user, AuthenticationSessionModel authSession) {
        String givenName = authSession.getClientNote("skilite_given_name");
        String familyName = authSession.getClientNote("skilite_family_name");
        String email = authSession.getClientNote("skilite_email");

        if (!isBlank(givenName)) user.setFirstName(givenName.trim());
        if (!isBlank(familyName)) user.setLastName(familyName.trim());
        if (!isBlank(email) && email.contains("@")) user.setEmail(email.trim());
    }

    private PhoneVerificationApiClient createApiClient(AuthenticationFlowContext context) {
        AuthenticatorConfigModel cfg = context.getAuthenticatorConfig();
        Map<String, String> map = cfg != null ? cfg.getConfig() : Map.of();

        String baseUrl = firstNonBlank(
                map.get(CONFIG_CLOUD_API_URL),
                System.getenv("SKILITE_CLOUD_API_INTERNAL_URL"),
                "http://host.docker.internal:5280");
        String secret = firstNonBlank(
                map.get(CONFIG_INTERNAL_SECRET),
                System.getenv("SKILITE_INTERNAL_AUTH_SECRET"),
                "skilite-dev-internal-phone-auth-secret");
        return new PhoneVerificationApiClient(baseUrl, secret);
    }

    private static String combineCountryAndPhone(String countryCode, String rawPhone) {
        String trimmed = rawPhone.trim();
        if (trimmed.startsWith("+")) return trimmed;
        String dial = isBlank(countryCode) ? "+233" : countryCode.trim();
        String digits = trimmed.replaceAll("[^0-9]", "");
        if (digits.startsWith("0")) digits = digits.replaceFirst("^0+", "");
        return dial + digits;
    }

    private static String maskPhone(String e164) {
        if (isBlank(e164) || e164.length() < 6) return "***";
        return e164.substring(0, 4) + "****" + e164.substring(e164.length() - 3);
    }

    private static boolean isDevRealm(RealmModel realm) {
        return realm != null && realm.getName() != null && realm.getName().toLowerCase().contains("dev");
    }

    private static String buildDisplayName(UserModel user) {
        String first = firstNonBlank(user.getFirstName(), "").trim();
        String last = firstNonBlank(user.getLastName(), "").trim();
        String full = (first + " " + last).trim();
        return full.isEmpty() ? "Skilite Researcher" : full;
    }

    private static String detectCountryCode(String phone) {
        if (isBlank(phone)) return "+233";
        String trimmed = phone.trim();
        for (String code : List.of("+233", "+234", "+254", "+27", "+44", "+1")) {
            if (trimmed.startsWith(code)) return code;
        }
        return "+233";
    }

    private static String stripCountryPrefix(String phone, String countryCode) {
        if (isBlank(phone)) return "";
        String trimmed = phone.trim();
        if (!isBlank(countryCode) && trimmed.startsWith(countryCode)) {
            return trimmed.substring(countryCode.length()).trim();
        }
        return trimmed;
    }

    private static boolean isBlank(String value) {
        return value == null || value.isBlank();
    }

    private static String firstNonBlank(String... values) {
        for (String v : values) {
            if (v != null && !v.isBlank()) return v;
        }
        return "";
    }

    @Override
    public boolean requiresUser() {
        return false;
    }

    @Override
    public boolean configuredFor(KeycloakSession session, RealmModel realm, UserModel user) {
        return true;
    }

    @Override
    public void setRequiredActions(KeycloakSession session, RealmModel realm, UserModel user) {}

    @Override
    public void close() {}
}
