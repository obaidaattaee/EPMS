{{- define "epms.image" -}}
{{- $reg := .root.Values.image.registry -}}
{{- $tag := default .root.Chart.AppVersion .root.Values.image.tag -}}
{{- if $reg }}{{ $reg }}/{{ end }}{{ .name }}:{{ $tag }}
{{- end -}}

{{- define "epms.labels" -}}
app.kubernetes.io/name: epms
app.kubernetes.io/instance: {{ .Release.Name }}
app.kubernetes.io/version: {{ .Chart.AppVersion | quote }}
app.kubernetes.io/managed-by: {{ .Release.Service }}
{{- end -}}

{{- define "epms.backendEnv" -}}
{{- if .Values.devAuth }}{{ fail "devAuth must never be enabled in a Helm deployment (dev identity headers are for Compose and tests only)" }}{{ end }}
- { name: ASPNETCORE_URLS, value: "http://+:8080" }
- { name: Epms__DevAuth, value: "false" }
{{- range $i, $d := .Values.deployment.baseDomains }}
- { name: Epms__BaseDomains__{{ $i }}, value: {{ $d | quote }} }
{{- end }}
- { name: Epms__DeploymentMode, value: {{ .Values.deployment.mode | quote }} }
- { name: Epms__Files__S3Endpoint, value: {{ .Values.external.s3.endpoint | quote }} }
- { name: Epms__Files__ClamAvHost, value: {{ .Values.external.clamav.host | quote }} }
- { name: Epms__Search__Url, value: {{ .Values.external.opensearch.url | quote }} }
- { name: Epms__KeycloakUrl, value: {{ .Values.external.keycloak.url | quote }} }
- { name: Epms__Oidc__Authority, value: {{ .Values.external.oidc.authority | quote }} }
- { name: Epms__Oidc__ClientId, value: {{ .Values.external.oidc.clientId | quote }} }
- { name: Epms__KeycloakAdmin__Url, value: {{ .Values.external.keycloak.url | quote }} }
- { name: OTEL_EXPORTER_OTLP_ENDPOINT, value: {{ .Values.external.otlp.endpoint | quote }} }
- { name: Epms__Aut__GotenbergUrl, value: {{ .Values.external.gotenberg.url | quote }} }
- { name: Epms__Aut__CollabUrl, value: "/collab" }
- { name: Epms__Ten__OperatorConsoleEnabled, value: {{ .Values.operatorConsole.enabled | quote }} }
{{- if .Values.operatorConsole.enabled }}
- { name: Epms__OperatorOidc__Authority, value: {{ .Values.operatorConsole.oidc.authority | quote }} }
- { name: Epms__OperatorOidc__ClientId, value: {{ .Values.operatorConsole.oidc.clientId | quote }} }
- name: Epms__OperatorOidc__ClientSecret
  valueFrom: { secretKeyRef: { name: {{ .Values.secrets.existingSecret }}, key: KEYCLOAK_OPERATOR_SECRET, optional: true } }
{{- end }}
- { name: ConnectionStrings__Valkey, value: {{ .Values.external.valkey.host | quote }} }
{{- $pg := .Values.external.postgres }}
{{- $s := .Values.secrets.existingSecret }}
{{- range $role := list "App" "Resolver" "Migrator" }}
- name: PG_{{ upper $role }}_PASSWORD
  valueFrom: { secretKeyRef: { name: {{ $s }}, key: EPMS_{{ upper $role }}_PASSWORD } }
- name: ConnectionStrings__{{ $role }}
  value: "Host={{ $pg.host }};Database={{ $pg.database }};Username=epms_{{ lower $role }};Password=$(PG_{{ upper $role }}_PASSWORD)"
{{- end }}
- name: Epms__Files__S3AccessKey
  valueFrom: { secretKeyRef: { name: {{ $s }}, key: S3_ACCESS_KEY } }
- name: Epms__Files__S3SecretKey
  valueFrom: { secretKeyRef: { name: {{ $s }}, key: S3_SECRET_KEY } }
- name: Epms__Crypto__MasterKey
  valueFrom: { secretKeyRef: { name: {{ $s }}, key: EPMS_MASTER_KEY } }
- name: Epms__Crypto__UrlSigningKey
  valueFrom: { secretKeyRef: { name: {{ $s }}, key: EPMS_URL_SIGNING_KEY } }
- name: Epms__Oidc__ClientSecret
  valueFrom: { secretKeyRef: { name: {{ $s }}, key: KEYCLOAK_BFF_SECRET } }
- name: Epms__KeycloakAdmin__ClientSecret
  valueFrom: { secretKeyRef: { name: {{ $s }}, key: KEYCLOAK_ADMIN_CLIENT_SECRET } }
- name: Epms__Aut__CollabSecret
  valueFrom: { secretKeyRef: { name: {{ $s }}, key: EPMS_COLLAB_SECRET } }
- name: Epms__Aut__InternalKey
  valueFrom: { secretKeyRef: { name: {{ $s }}, key: EPMS_INTERNAL_KEY } }
{{- end -}}

{{- define "epms.securityContext" -}}
securityContext:
  runAsNonRoot: true
  allowPrivilegeEscalation: false
  readOnlyRootFilesystem: true
  capabilities: { drop: [ALL] }
{{- end -}}
