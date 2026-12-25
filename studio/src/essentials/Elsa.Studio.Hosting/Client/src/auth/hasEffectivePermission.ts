/** Whether one of the permissions of a session grants the required one, by the rules of the server: a wildcard counts, and "manage" includes "read". */
export function hasEffectivePermission(grants: readonly string[], requirement: string) {
  const [requiredResource, requiredVerb] = requirement.normalize("NFC").toUpperCase().split(":");
  return grants.some(grant => {
    const canonical = grant.normalize("NFC").toUpperCase();
    if (!canonical || canonical !== canonical.trim() || containsWhitespaceOrControl(canonical)) return false;
    if (canonical === "*") return true;
    const separator = canonical.indexOf(":");
    if (separator <= 0 || separator !== canonical.lastIndexOf(":") || separator === canonical.length - 1) return false;
    const resource = canonical.slice(0, separator);
    const verb = canonical.slice(separator + 1);
    if (verb.includes("/") || (verb.includes("*") && verb !== "*")) return false;
    const wholeResource = resource === "*";
    const resourceSegments = resource.split("/");
    const subtree = resourceSegments.length > 1 && resourceSegments.at(-1) === "*";
    const namedSegments = subtree ? resourceSegments.slice(0, -1) : resourceSegments;
    if (!wholeResource && namedSegments.some(segment => !segment || segment.includes("*"))) return false;
    if (!subtree && !wholeResource && resource.includes("*")) return false;
    if (wholeResource && resourceSegments.length !== 1) return false;
    const resourceMatches = wholeResource
      || resource === requiredResource
      || (subtree && (requiredResource === resource.slice(0, -2) || requiredResource.startsWith(resource.slice(0, -1))));
    const verbMatches = verb === "*" || verb === requiredVerb || (verb === "MANAGE" && requiredVerb === "READ");
    return resourceMatches && verbMatches;
  });
}

function containsWhitespaceOrControl(value: string) {
  return Array.from(value).some(character => {
    const codePoint = character.codePointAt(0)!;
    return /\s/u.test(character) || codePoint <= 0x1f || (codePoint >= 0x7f && codePoint <= 0x9f);
  });
}
