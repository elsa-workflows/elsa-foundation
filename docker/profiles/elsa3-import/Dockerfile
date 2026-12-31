# syntax=docker/dockerfile:1
# check=skip=InvalidDefaultArgInFrom

ARG FOUNDATION_IMAGE
FROM ${FOUNDATION_IMAGE}
ARG FOUNDATION_IMAGE
LABEL org.opencontainers.image.base.name="${FOUNDATION_IMAGE}"
ENV ConnectionStrings__Elsa="Data Source=/app/data/elsa.db"
COPY app/ /app/
COPY settings/appsettings.json shells.json /app/
