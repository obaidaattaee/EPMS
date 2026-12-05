<#-- M01 §7.1 step 2: six single-digit boxes (LTR even in Arabic), auto-advance, paste fills all. Joined into "otp" on submit. -->
<#import "template.ftl" as layout>
<@layout.registrationLayout displayMessage=!messagesPerField.existsError('totp'); section>
  <#if section = "header">
    ${msg("loginTotpTitle")}
  <#elseif section = "form">
    <form id="kc-otp-login-form" class="pf-v5-c-form" action="${url.loginAction}" method="post" novalidate>
      <#if otpLogin.userOtpCredentials?size gt 1>
        <div class="pf-v5-c-form__group">
          <#list otpLogin.userOtpCredentials as c>
            <label class="pf-v5-c-radio">
              <input class="pf-v5-c-radio__input" type="radio" name="selectedCredentialId" value="${c.id}" <#if c.id == otpLogin.selectedCredentialId>checked</#if>>
              <span class="pf-v5-c-radio__label">${c.userLabel}</span>
            </label>
          </#list>
        </div>
      <#else>
        <input type="hidden" name="selectedCredentialId" value="${otpLogin.selectedCredentialId!''}">
      </#if>
      <div class="pf-v5-c-form__group">
        <label class="pf-v5-c-form__label" for="otp-0"><span class="pf-v5-c-form__label-text">${msg("loginOtpOneTime")}</span></label>
        <p class="epms-otp-help">${msg("epmsOtpHelp")}</p>
        <div class="epms-otp" dir="ltr" role="group" aria-label="${msg("loginOtpOneTime")}">
          <#list 0..5 as i>
            <input id="otp-${i}" class="epms-otp-box" type="text" inputmode="numeric" pattern="[0-9]*" maxlength="1"
              <#if i == 0>autocomplete="one-time-code" autofocus<#else>autocomplete="off"</#if>
              aria-label="${msg("epmsOtpDigit", (i + 1)?c)}" aria-invalid="<#if messagesPerField.existsError('totp')>true<#else>false</#if>">
          </#list>
        </div>
        <input type="hidden" id="otp" name="otp">
        <#if messagesPerField.existsError('totp')>
          <p class="pf-v5-c-helper-text__item-text pf-m-error" id="input-error-otp" aria-live="polite">${kcSanitize(messagesPerField.get('totp'))?no_esc}</p>
        </#if>
      </div>
      <div class="pf-v5-c-form__group pf-m-action">
        <button class="pf-v5-c-button pf-m-primary pf-m-block" name="login" id="kc-login" type="submit">${msg("doSubmit")}</button>
      </div>
    </form>
    <script>
      (function () {
        var boxes = Array.prototype.slice.call(document.querySelectorAll('.epms-otp-box'));
        var hidden = document.getElementById('otp');
        function fill(digits, from) {
          for (var k = 0; k < digits.length && from + k < boxes.length; k++) boxes[from + k].value = digits[k];
          var next = Math.min(from + digits.length, boxes.length - 1);
          boxes[next].focus();
        }
        boxes.forEach(function (b, i) {
          b.addEventListener('input', function () {
            var d = b.value.replace(/\D/g, '');
            b.value = '';
            if (d) fill(d.split(''), i);
          });
          b.addEventListener('keydown', function (e) {
            if (e.key === 'Backspace' && !b.value && i > 0) { boxes[i - 1].value = ''; boxes[i - 1].focus(); e.preventDefault(); }
            if (e.key === 'ArrowLeft' && i > 0) boxes[i - 1].focus();
            if (e.key === 'ArrowRight' && i < boxes.length - 1) boxes[i + 1].focus();
          });
          b.addEventListener('paste', function (e) {
            var d = ((e.clipboardData || window.clipboardData).getData('text') || '').replace(/\D/g, '').slice(0, 6);
            if (d) { e.preventDefault(); fill(d.split(''), 0); }
          });
        });
        document.getElementById('kc-otp-login-form').addEventListener('submit', function () {
          hidden.value = boxes.map(function (b) { return b.value; }).join('');
        });
      })();
    </script>
  </#if>
</@layout.registrationLayout>
