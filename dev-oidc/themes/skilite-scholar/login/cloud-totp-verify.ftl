<#import "template.ftl" as layout>
<@layout.skiliteLayout
    title="Verify with Authenticator App"
    subtitle="Enter the 6-digit code from your enrolled Skilite Cloud authenticator for ${maskedPhone!''}. No SMS needed."
    stepLabel="Cloud Authenticator Sign-In"
    showDevNotice=(isDevRealm!false)>

  <form action="${url.loginAction}" method="post" data-sk-loading="true">
    <input type="hidden" name="skiliteAction" value="submit" />
    <input type="hidden" id="verificationCode" name="verificationCode" value="" />

    <div class="sk-field">
      <label class="sk-label" for="otp-0">6-digit Skilite Cloud authenticator code</label>
      <div class="sk-otp-grid" role="group" aria-label="Six digit cloud authenticator code">
        <input id="otp-0" class="sk-otp-digit" type="text" inputmode="numeric" maxlength="6" autocomplete="one-time-code" aria-label="Digit 1" />
        <input id="otp-1" class="sk-otp-digit" type="text" inputmode="numeric" maxlength="1" aria-label="Digit 2" />
        <input id="otp-2" class="sk-otp-digit" type="text" inputmode="numeric" maxlength="1" aria-label="Digit 3" />
        <input id="otp-3" class="sk-otp-digit" type="text" inputmode="numeric" maxlength="1" aria-label="Digit 4" />
        <input id="otp-4" class="sk-otp-digit" type="text" inputmode="numeric" maxlength="1" aria-label="Digit 5" />
        <input id="otp-5" class="sk-otp-digit" type="text" inputmode="numeric" maxlength="1" aria-label="Digit 6" />
      </div>
      <div class="sk-hint">Use your <strong>Skilite Scholar Cloud</strong> entry (not your local offline desktop entry).</div>
    </div>

    <div class="sk-btn-stack">
      <button type="submit" class="sk-btn sk-btn-primary" data-loading-text="Verifying authenticator code…">
        Verify &amp; Sign In
      </button>
    </div>
  </form>

  <div class="sk-links-row">
    <form action="${url.loginAction}" method="post" style="margin:0">
      <input type="hidden" name="skiliteAction" value="switch_sms_recovery" />
      <button type="submit" class="sk-link-btn">Lost your authenticator? Verify with phone code</button>
    </form>
    <form action="${url.loginAction}" method="post" style="margin:0">
      <input type="hidden" name="skiliteAction" value="change_phone" />
      <button type="submit" class="sk-link-btn">Change phone number</button>
    </form>
  </div>
</@layout.skiliteLayout>
