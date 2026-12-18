<#macro skiliteLayout title="" subtitle="" stepLabel="" showDevNotice=false>
<!DOCTYPE html>
<html lang="en">
<head>
  <meta charset="utf-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1.0" />
  <meta name="robots" content="noindex, nofollow" />
  <title>${title} — Skilite Scholar</title>
  <link rel="icon" type="image/svg+xml" href="${url.resourcesPath}/img/skilite-logo.svg" />
  <link rel="stylesheet" href="${url.resourcesPath}/css/skilite-auth.css" />
  <script src="${url.resourcesPath}/js/skilite-auth.js" defer></script>
</head>
<body>
  <div class="sk-shell">
    <header class="sk-topbar">
      <div class="sk-brand-inline">
        <img src="${url.resourcesPath}/img/skilite-logo.svg" alt="Skilite Scholar Logo" />
        <div>
          <span class="sk-brand-name">Skilite Scholar</span>
          <span class="sk-brand-sub">Cloud Account Security</span>
        </div>
      </div>
      <div class="sk-topbar-actions">
        <#if showDevNotice>
          <span class="sk-dev-pill">Development Identity</span>
        </#if>
        <button id="sk-theme-toggle" type="button" class="sk-theme-btn" aria-label="Switch color appearance">
          <span id="sk-theme-label">Dark mode</span>
        </button>
      </div>
    </header>

    <main class="sk-main">
      <section class="sk-card" role="region" aria-label="${title}">
        <div class="sk-card-header">
          <#if stepLabel?has_content>
            <div class="sk-step-badge">${stepLabel}</div>
          </#if>
          <h1 class="sk-title">${title}</h1>
          <#if subtitle?has_content>
            <p class="sk-subtitle">${subtitle}</p>
          </#if>
        </div>

        <#if message?has_content>
          <div class="sk-alert <#if message.type == 'error'>sk-alert-error<#elseif message.type == 'success'>sk-alert-success<#elseif message.type == 'warning'>sk-alert-warning<#else>sk-alert-info</#if>" role="alert">
            ${kcSanitize(message.summary)?no_esc}
          </div>
        </#if>

        <#nested>
      </section>
    </main>

    <footer class="sk-footer">
      Skilite Scholar Desktop Edition · Passwordless Academic Cloud Identity · Local research files remain on your device unless you enable sync.
    </footer>
  </div>
</body>
</html>
</#macro>

<#macro countrySelect selected="+233">
  <select id="countryCode" name="countryCode" class="sk-select" aria-label="Country dialling code">
    <option value="+233" <#if selected == "+233">selected</#if>>Ghana (+233)</option>
    <option value="+234" <#if selected == "+234">selected</#if>>Nigeria (+234)</option>
    <option value="+254" <#if selected == "+254">selected</#if>>Kenya (+254)</option>
    <option value="+27" <#if selected == "+27">selected</#if>>South Africa (+27)</option>
    <option value="+44" <#if selected == "+44">selected</#if>>UK (+44)</option>
    <option value="+1" <#if selected == "+1">selected</#if>>US / Canada (+1)</option>
    <option value="" <#if selected == "">selected</#if>>International (+)</option>
  </select>
</#macro>
