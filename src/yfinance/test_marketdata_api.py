import json
import unittest
from unittest import mock

import pandas as pd

import marketdata_api


class MarketDataApiTests(unittest.TestCase):
	@mock.patch.object(marketdata_api.yf, "Ticker")
	def test_history_nan_is_serialized_as_a_string(self, ticker_factory):
		ticker = ticker_factory.return_value
		ticker.info = {"symbol": "TEST", "quoteType": "EQUITY"}
		ticker.isin = "-"
		ticker.history.return_value = pd.DataFrame(
			{"Open": [1.0, 2.0], "Close": [float("nan"), 3.0], "Dividends": [0.0, 1.0]},
			index=pd.DatetimeIndex(["2025-01-01", "2025-01-02"], name="Date"),
		)

		response = marketdata_api.app.test_client().get("/security?symbol=TEST&startdate=2025-01-01")

		self.assertEqual(response.status_code, 200)
		data = json.loads(response.get_data(as_text=True), parse_constant=lambda value: self.fail(f"Invalid JSON constant: {value}"))
		self.assertEqual(data["history"][0]["Date"], "2025-01-01")
		self.assertEqual(data["history"][0]["Close"], "NaN")
		self.assertEqual(data["history"][1]["Close"], 3.0)
		ticker.history.assert_called_once_with(start="2025-01-01", interval="1d", auto_adjust=False)


	@mock.patch.object(marketdata_api.yf, "Ticker")
	def test_transport_failure_is_reported_as_503_upstream_unavailable(self, ticker_factory):
		try:
			try:
				raise ConnectionError("Failed to resolve host")
			except ConnectionError as inner:
				raise RuntimeError("fetch failed") from inner
		except RuntimeError as wrapped:
			ticker_factory.side_effect = wrapped

		response = marketdata_api.app.test_client().get("/security?symbol=TEST&startdate=2025-01-01")

		self.assertEqual(response.status_code, 503)
		self.assertEqual(response.get_json()["error_kind"], "upstream_unavailable")

	@mock.patch.object(marketdata_api.yf, "Ticker")
	def test_other_failures_remain_500_without_error_kind(self, ticker_factory):
		ticker_factory.side_effect = ValueError("bad data")

		response = marketdata_api.app.test_client().get("/security?symbol=TEST&startdate=2025-01-01")

		self.assertEqual(response.status_code, 500)
		self.assertNotIn("error_kind", response.get_json())


if __name__ == "__main__":
	unittest.main()
