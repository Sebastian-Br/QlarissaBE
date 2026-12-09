# QlarissaBE

## PyFinance history data

The Python market-data endpoint serializes missing history values as the JSON string `"NaN"`. When the market is open, the client first discards the unfinished last history row. It then logs and discards any remaining row containing a non-finite numeric value, including its associated dividend or split. Deploy the updated Python endpoint alongside the client: bare `NaN` is not valid JSON and cannot be read by `System.Text.Json`.

## TODO:

Add overview over backend architecture, important endpoints, setup, database layout, etc.

