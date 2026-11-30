"use strict";
fetch("/api/points-example/status", { cache: "no-store" })
  .then(response => response.ok ? response.json() : null)
  .then(status => {
    const link = document.getElementById("points-example-nav");
    if (link) link.hidden = status?.enabled !== true || status?.isFictional !== true;
  })
  .catch(() => {});
