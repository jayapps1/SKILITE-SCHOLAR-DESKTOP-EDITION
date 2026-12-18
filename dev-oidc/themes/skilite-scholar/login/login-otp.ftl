<#import "template.ftl" as layout>
<@layout.skiliteLayout
    title="Additional Verification"
    subtitle="Enter the 6-digit code from your enrolled Skilite Cloud authenticator app to finish signing in."
    stepLabel="Cloud Authenticator"
    showDevNotice=(realm.name?lower_case?contains("dev"))>

  <form id="kc-otp-login-form" action="${url.loginAction}" method="post" data-sk-loading="true">
    <div class="sk-field">
      <label class="sk-label" for="otp">6-digit authenticator code</label>
      <input id="otp" name="otp" type="text" inputmode="numeric" autocomplete="one-time-code" class="sk-input" placeholder="123456" autofocus required />
      <div class="sk-hint">This verifies your separately enrolled cloud authenticator, independent of your local desktop authenticator.</div>
    </div>

    <div class="sk-btn-stack">
      <button type="submit" name="login" class="sk-btn sk-btn-primary" data-loading-text="Verifying…">
        Verify &amp; Continue
      </button>
    </div>
  </form>
</@layout.skiliteLayout>
