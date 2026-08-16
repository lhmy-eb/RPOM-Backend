# Print Configuration Reload Design

## Problem

The cashier and kitchen printer-configuration panel can save a mapping from a print type to a Windows printer, but it cannot restore that mapping after the page reloads. `SavePrintConfig` persists the row in `print_configs`; the two read endpoints only return active rows from `printers`. The Operations frontend therefore recreates its controlled select state from an empty object and renders every print type as unselected.

## Scope

This change makes the existing counter and kitchen-station printer-list responses include the saved mappings for that scope. It then hydrates the shared Operations frontend panel from those mappings whenever the panel opens.

The change does not add new routes, change printer registration, change save semantics, or alter print-job routing.

## API Contract

Both existing responses gain a `configs` collection:

```json
{
  "printers": [
    {
      "printerName": "EPSON_A",
      "ipAddress": "192.168.1.50"
    }
  ],
  "configs": [
    {
      "printType": "TAM_TINH",
      "printerName": "EPSON_A"
    }
  ]
}
```

The affected routes remain:

- `GET /api/cashier/printers?counterId={id}`
- `GET /api/kitchen/printers?kitchenStationId={id}`

Adding a response property is backward-compatible for existing clients. A shared response shape is unnecessary because the two application queries already own separate response records and are kept parallel by tests.

Each handler performs two scope-filtered, no-tracking queries:

- `printers` contains active registered printers for the requested counter or kitchen station, as today.
- `configs` contains every saved `PrintConfig` for the requested scope, projected to `printType` and `printerName`.

The configuration query does not join to active printers. This intentionally preserves visibility when a previously selected Windows printer has since disappeared or been marked inactive.

## Frontend Behavior

`PrinterListResponse` gains `configs: PrintConfigItem[]`. When the shared `PrintConfigPanel` opens, its existing request loads both available printers and saved mappings. On success, the panel replaces its local state with the server snapshot:

```ts
setPrinters(data.printers)
setSelection(Object.fromEntries(data.configs.map((config) => [config.printType, config.printerName])))
```

Replacing rather than merging prevents old selections from leaking between scopes or surviving a server-side change.

Each configured print type displays its saved printer immediately. If that printer is absent from the active `printers` collection, the select includes a disabled synthetic option labeled `<printer name> (không hoạt động)`. The user can see the stale assignment but must choose an active printer before saving a replacement.

The existing save request and success notification remain unchanged. A successful save already leaves the selected value in local state, while the next open reloads the authoritative mapping from the server.

## Error Handling

If the list request fails, the panel reports the existing API error and clears printer and selection state so it cannot display data from an earlier scope.

An inactive configured printer is not treated as a request error. It is a valid persisted mapping with an unavailable target and is rendered as a warning state in the select.

## Testing

Backend application tests cover both scopes:

- the requested scope returns its active printers and its saved print-type mappings;
- mappings from another counter or kitchen station do not leak into the response;
- a saved mapping remains visible even when its printer is inactive.

Frontend logic is extracted into small pure helpers so it can be tested without introducing a component-test framework:

- mappings become the expected controlled-select record;
- a configured printer missing from the active list is identified as inactive;
- an active configured printer is not duplicated as a synthetic option.

The final verification runs the focused backend tests, the frontend helper test, the frontend TypeScript/Vite build, and the relevant backend test project.

## Success Criteria

- Reloading Cashier and reopening printer configuration shows the saved printer for `TAM_TINH`, `KET_THUC`, and `KIEM_MON` when configured.
- Reloading Kitchen and reopening printer configuration shows the saved printer for `BEP` when configured.
- Counter and kitchen-station mappings remain isolated by scope.
- Inactive configured printers remain visible with an explicit warning and can be replaced with an active printer.
- Existing save and print-job behavior is unchanged.
