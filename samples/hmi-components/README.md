# HMI Component SDK sample: custom dashboard

This directory contains two manifests for the same component id:

- `custom-dashboard/manifest.json`: version `1.0.0`
- `custom-dashboard-v1.1.0/manifest.json`: version `1.1.0` (adds a `subtitle` parameter)

The package is declarative: it contains only `manifest.json`, its RSA-SHA256 signature
`manifest.sig`, and optional `README.md` or `LICENSE`. No JavaScript or HTML is executed by
the host.

Generate a development key pair and build signed ZIP packages:

```powershell
node tools/hmi-components/sign-component-package.mjs --generate-key `
  --private-key .tmp/hmi-demo-private.pem --public-key .tmp/hmi-demo-public.pem

node tools/hmi-components/sign-component-package.mjs `
  --dir samples/hmi-components/custom-dashboard `
  --private-key .tmp/hmi-demo-private.pem `
  --output .tmp/custom-dashboard-1.0.0.zip

node tools/hmi-components/sign-component-package.mjs `
  --dir samples/hmi-components/custom-dashboard-v1.1.0 `
  --private-key .tmp/hmi-demo-private.pem `
  --output .tmp/custom-dashboard-1.1.0.zip
```

Configure the public key in `Scada:HmiComponentTrustedPublicKeys` (or an array setting) and keep
`Scada:HmiComponentRequireSignature=true`. For local experiments only, signature enforcement can
be disabled with `Scada:HmiComponentRequireSignature=false`.

Then open **HMI Library → Extensions**, choose the ZIP, run precheck, install, configure an
instance on a screen, publish it, upgrade with the 1.1.0 ZIP, and roll back from the manager.
Published screens keep rendering the component version pinned at publication time.
