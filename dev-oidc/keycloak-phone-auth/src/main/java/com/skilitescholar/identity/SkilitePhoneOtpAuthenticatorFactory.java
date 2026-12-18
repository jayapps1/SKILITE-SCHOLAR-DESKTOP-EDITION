package com.skilitescholar.identity;

import org.keycloak.Config;
import org.keycloak.authentication.Authenticator;
import org.keycloak.authentication.AuthenticatorFactory;
import org.keycloak.models.AuthenticationExecutionModel;
import org.keycloak.models.KeycloakSession;
import org.keycloak.models.KeycloakSessionFactory;
import org.keycloak.provider.ProviderConfigProperty;

import java.util.List;

/**
 * Registers the Skilite Scholar passwordless Phone + SMS OTP authenticator in Keycloak 26.
 */
public final class SkilitePhoneOtpAuthenticatorFactory implements AuthenticatorFactory {

    public static final String PROVIDER_ID = "skilite-phone-otp-authenticator";
    private static final SkilitePhoneOtpAuthenticator SINGLETON = new SkilitePhoneOtpAuthenticator();

    private static final AuthenticationExecutionModel.Requirement[] REQUIREMENTS = {
            AuthenticationExecutionModel.Requirement.REQUIRED,
            AuthenticationExecutionModel.Requirement.ALTERNATIVE,
            AuthenticationExecutionModel.Requirement.DISABLED
    };

    @Override
    public String getId() {
        return PROVIDER_ID;
    }

    @Override
    public String getDisplayType() {
        return "Skilite Passwordless Phone & SMS OTP";
    }

    @Override
    public String getReferenceCategory() {
        return "phone-otp";
    }

    @Override
    public boolean isConfigurable() {
        return true;
    }

    @Override
    public AuthenticationExecutionModel.Requirement[] getRequirementChoices() {
        return REQUIREMENTS;
    }

    @Override
    public boolean isUserSetupAllowed() {
        return false;
    }

    @Override
    public String getHelpText() {
        return "Passwordless international phone sign-in and registration verified via Skilite Cloud server-side SMS OTP.";
    }

    @Override
    public List<ProviderConfigProperty> getConfigProperties() {
        ProviderConfigProperty apiUrl = new ProviderConfigProperty();
        apiUrl.setName(SkilitePhoneOtpAuthenticator.CONFIG_CLOUD_API_URL);
        apiUrl.setLabel("Skilite Cloud API Base URL");
        apiUrl.setHelpText("Internal base URL of SkiliteScholar.Cloud.Api (for example, http://host.docker.internal:5280).");
        apiUrl.setType(ProviderConfigProperty.STRING_TYPE);
        apiUrl.setDefaultValue("http://host.docker.internal:5280");

        ProviderConfigProperty secret = new ProviderConfigProperty();
        secret.setName(SkilitePhoneOtpAuthenticator.CONFIG_INTERNAL_SECRET);
        secret.setLabel("Internal Verification Auth Secret");
        secret.setHelpText("Shared secret matching PhoneVerification:InternalAuthSecret on SkiliteScholar.Cloud.Api.");
        secret.setType(ProviderConfigProperty.PASSWORD);
        secret.setSecret(true);

        return List.of(apiUrl, secret);
    }

    @Override
    public Authenticator create(KeycloakSession session) {
        return SINGLETON;
    }

    @Override
    public void init(Config.Scope config) {}

    @Override
    public void postInit(KeycloakSessionFactory factory) {}

    @Override
    public void close() {}
}
