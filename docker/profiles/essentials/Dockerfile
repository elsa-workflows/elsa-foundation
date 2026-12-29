# syntax=docker/dockerfile:1
# check=skip=InvalidDefaultArgInFrom

ARG FOUNDATION_IMAGE
FROM ${FOUNDATION_IMAGE}
ARG FOUNDATION_IMAGE
LABEL org.opencontainers.image.base.name="${FOUNDATION_IMAGE}"
COPY app/ /app/
# Module management writes to these two.
COPY --chown=$APP_UID:$APP_UID settings/appsettings.json shells.json /app/
COPY settings/appsettings.Production.json settings/appsettings.Development.json shells.Production.json shells.PostgreSql.json /app/
