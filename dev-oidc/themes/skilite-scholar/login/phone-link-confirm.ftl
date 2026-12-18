<#import "template.ftl" as layout>
<@layout.skiliteLayout
    title="Confirm Desktop Account Linking"
    subtitle="Authorize Skilite Scholar Desktop to connect to your verified Skilite Cloud account and continue to checkout."
    stepLabel="Device Linking"
    showDevNotice=(isDevRealm!false)>

  <div class="sk-summary-box">
    <div class="sk-summary-row">
      <span class="sk-summary-label">Verified Phone</span>
      <span class="sk-summary-value">
        ${verifiedPhone!''}
        <span class="sk-verified-tag">Verified</span>
      </span>
    </div>
    <div class="sk-summary-row">
      <span class="sk-summary-label">Verified By</span>
      <span class="sk-summary-value">${authMethodLabel!'Phone SMS Verification'}</span>
    </div>
    <div class="sk-summary-row">
      <span class="sk-summary-label">Cloud Authenticator</span>
      <span class="sk-summary-value">
        <#if hasCloudTotp!false>
          <span class="sk-verified-tag">Enrolled</span>
        <#else>
          Not enrolled yet
        </#if>
      </span>
    </div>
    <div class="sk-summary-row">
      <span class="sk-summary-label">Account Name</span>
      <span class="sk-summary-value">${accountDisplayName!'Skilite Researcher'}</span>
    </div>
    <#if accountEmail?has_content>
      <div class="sk-summary-row">
        <span class="sk-summary-label">Email</span>
        <span class="sk-summary-value">${accountEmail}</span>
      </div>
    </#if>
  </div>

  <#if canEnrollCloudTotp!false>
    <div class="sk-callout-card">
      <p class="sk-callout-title">Sign in faster next time without SMS</p>
      <p class="sk-callout-body">
        Enroll a separate Skilite Cloud Authenticator (Google Authenticator, Microsoft Authenticator, or 2FAS) using a QR code. Your local desktop authenticator stays strictly on this computer and is never uploaded.
      </p>
      <form action="${url.loginAction}" method="post" style="margin:0">
        <input type="hidden" name="skiliteAction" value="start_totp_enroll" />
        <button type="submit" class="sk-btn sk-btn-secondary">
          Set up Cloud Authenticator App (Recommended)
        </button>
      </form>
    </div>
  </#if>

  <form action="${url.loginAction}" method="post" data-sk-loading="true" class="sk-btn-stack">
    <input type="hidden" name="skiliteAction" value="confirm_link" />
    <button type="submit" class="sk-btn sk-btn-primary" data-loading-text="Returning to Skilite Scholar Desktop…">
      Approve &amp; Continue to Checkout
    </button>
  </form>

  <div class="sk-links-row" style="justify-content:center; margin-top:14px">
    <form action="${url.loginAction}" method="post" style="margin:0">
      <input type="hidden" name="skiliteAction" value="open_profile" />
      <button type="submit" class="sk-link-btn">Add or update optional profile details</button>
    </form>
  </div>
</@layout.skiliteLayout>
