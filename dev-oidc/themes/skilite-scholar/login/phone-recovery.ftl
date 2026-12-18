<#import "template.ftl" as layout>
<@layout.skiliteLayout
    title="Recover your Skilite Cloud account"
    subtitle="Verify ownership of your registered phone number to restore access and re-link this desktop device."
    stepLabel="Account Recovery"
    showDevNotice=(isDevRealm!false)>

  <form action="${url.loginAction}" method="post" data-sk-loading="true">
    <input type="hidden" name="skiliteAction" value="submit" />
    <input type="hidden" name="mode" value="recovery" />

    <div class="sk-field">
      <label class="sk-label" for="phoneNumber">Registered phone number</label>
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
      <div class="sk-hint">If your account has an additional cloud authenticator enrolled, you will be asked to confirm it next.</div>
    </div>

    <div class="sk-btn-stack">
      <button type="submit" class="sk-btn sk-btn-primary" data-loading-text="Sending recovery code…">
        Send Recovery Verification Code
      </button>
    </div>
  </form>

  <div class="sk-links-row">
    <form action="${url.loginAction}" method="post" style="margin:0">
      <input type="hidden" name="skiliteAction" value="switch_signin" />
      <button type="submit" class="sk-link-btn">Back to phone sign-in</button>
    </form>
  </div>
</@layout.skiliteLayout>
