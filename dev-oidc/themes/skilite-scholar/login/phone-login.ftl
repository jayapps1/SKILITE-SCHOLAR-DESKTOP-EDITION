<#import "template.ftl" as layout>
<@layout.skiliteLayout
    title="Sign in to Skilite Cloud"
    subtitle="Choose phone verification (SMS) or your enrolled Skilite Cloud authenticator app. No password required."
    stepLabel="Passwordless Sign-In"
    showDevNotice=(isDevRealm!false)>

  <#if hasPrefilledPhone!false>
    <div class="sk-alert sk-alert-info">
      Phone number prefilled from your authenticated Skilite Scholar Desktop profile. You may edit it if needed.
    </div>
  </#if>

  <form action="${url.loginAction}" method="post" data-sk-loading="true">
    <input type="hidden" name="mode" value="signin" />

    <div class="sk-field">
      <label class="sk-label" for="phoneNumber">Phone number</label>
      <div class="sk-phone-row">
        <@layout.countrySelect selected=(countryCode!"+233") />
        <input id="phoneNumber"
               name="phoneNumber"
               type="tel"
               class="sk-input"
               value="${phoneNumber!''}"
               placeholder="054 123 4567"
               autocomplete="tel"
               autofocus
               required />
      </div>
      <div class="sk-hint">Ghana (+233) is selected by default. You may also enter a full international number (e.g., +447911123456).</div>
    </div>

    <div class="sk-btn-stack">
      <button type="submit" name="skiliteAction" value="submit" class="sk-btn sk-btn-primary" data-loading-text="Sending verification code…">
        Continue with Verification Code (SMS)
      </button>
      <button type="submit" name="skiliteAction" value="use_authenticator" class="sk-btn sk-btn-secondary">
        Use authenticator app
      </button>
    </div>
  </form>

  <div class="sk-hint" style="margin-top:10px; text-align:center">
    <strong>Use authenticator app</strong> verifies your separately enrolled Skilite Cloud TOTP credential (Google Authenticator, Microsoft Authenticator, 2FAS) without sending an SMS.
  </div>

  <div class="sk-links-row">
    <form action="${url.loginAction}" method="post" style="margin:0">
      <input type="hidden" name="skiliteAction" value="switch_register" />
      <button type="submit" class="sk-link-btn">New to Skilite Cloud? Create account</button>
    </form>
    <form action="${url.loginAction}" method="post" style="margin:0">
      <input type="hidden" name="skiliteAction" value="switch_recovery" />
      <button type="submit" class="sk-link-btn">Recover account</button>
    </form>
  </div>

  <div class="sk-divider">Existing email account</div>

  <form action="${url.loginAction}" method="post">
    <input type="hidden" name="skiliteAction" value="legacy_login" />
    <button type="submit" class="sk-btn sk-btn-secondary">
      Sign in with email &amp; password
    </button>
  </form>
</@layout.skiliteLayout>
