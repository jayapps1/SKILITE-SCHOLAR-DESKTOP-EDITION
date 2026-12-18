<#import "template.ftl" as layout>
<@layout.skiliteLayout
    title="Verify your phone number"
    subtitle="Enter the 6-digit verification code sent to ${maskedPhone!''}."
    stepLabel="Phone Verification"
    showDevNotice=(isDevRealm!false)>

  <form action="${url.loginAction}" method="post" data-sk-loading="true">
    <input type="hidden" name="skiliteAction" value="submit" />
    <input type="hidden" id="verificationCode" name="verificationCode" value="" />

    <div class="sk-field">
      <label class="sk-label" for="otp-0">6-digit verification code</label>
      <div class="sk-otp-grid" role="group" aria-label="Six digit verification code">
        <input id="otp-0" class="sk-otp-digit" type="text" inputmode="numeric" maxlength="6" autocomplete="one-time-code" aria-label="Digit 1" />
        <input id="otp-1" class="sk-otp-digit" type="text" inputmode="numeric" maxlength="1" aria-label="Digit 2" />
        <input id="otp-2" class="sk-otp-digit" type="text" inputmode="numeric" maxlength="1" aria-label="Digit 3" />
        <input id="otp-3" class="sk-otp-digit" type="text" inputmode="numeric" maxlength="1" aria-label="Digit 4" />
        <input id="otp-4" class="sk-otp-digit" type="text" inputmode="numeric" maxlength="1" aria-label="Digit 5" />
        <input id="otp-5" class="sk-otp-digit" type="text" inputmode="numeric" maxlength="1" aria-label="Digit 6" />
      </div>
      <div class="sk-hint">Codes expire in 5 minutes and can only be used once.</div>
    </div>

    <div class="sk-btn-stack">
      <button type="submit" class="sk-btn sk-btn-primary" data-loading-text="Verifying code…">
        Verify &amp; Continue
      </button>
    </div>
  </form>

  <div class="sk-links-row">
    <form action="${url.loginAction}" method="post" style="margin:0">
      <input type="hidden" name="skiliteAction" value="resend_code" />
      <button id="sk-resend-btn"
              type="submit"
              class="sk-link-btn"
              data-cooldown="${resendCooldown!'60'}">
        <span id="sk-resend-countdown">Resend verification code</span>
      </button>
    </form>

    <form action="${url.loginAction}" method="post" style="margin:0">
      <input type="hidden" name="skiliteAction" value="change_phone" />
      <button type="submit" class="sk-link-btn">Use a different number</button>
    </form>
  </div>
</@layout.skiliteLayout>
