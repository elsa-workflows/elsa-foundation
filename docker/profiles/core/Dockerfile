# syntax=docker/dockerfile:1
# check=skip=InvalidDefaultArgInFrom

ARG FOUNDATION_IMAGE
FROM ${FOUNDATION_IMAGE}
ARG FOUNDATION_IMAGE
LABEL org.opencontainers.image.base.name="${FOUNDATION_IMAGE}"
ENV ConnectionStrings__Elsa="Data Source=/app/data/elsa.db"
ENV Elsa__Authentication__Enabled=true Elsa__Identity__OpenIddict__EntityFrameworkCore__Enabled=true
COPY app/ /app/
COPY settings/appsettings.json shells.json /app/
