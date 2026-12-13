import importlib
import socket
from datetime import datetime

from flask import Flask, jsonify, request
import yfinance as yf

app = Flask(__name__)

UPSTREAM_UNAVAILABLE = "upstream_unavailable"


def _transient_network_error_types():
    types = [ConnectionError, TimeoutError, socket.gaierror, socket.timeout]
    for module_name in ("requests.exceptions", "curl_cffi.requests.exceptions"):
        try:
            module = importlib.import_module(module_name)
        except ImportError:
            continue
        types.extend(getattr(module, name) for name in ("ConnectionError", "Timeout") if hasattr(module, name))
    return tuple(types)


_TRANSIENT_NETWORK_ERRORS = _transient_network_error_types()


def _is_upstream_unavailable(exc):
    """True for transport-level failures (DNS, refused/reset connection, timeout) anywhere in the exception chain.

    HTTP-level or data errors (unknown symbol, rate limiting, parsing) are deliberately not included.
    """
    seen = set()
    while exc is not None and id(exc) not in seen:
        if isinstance(exc, _TRANSIENT_NETWORK_ERRORS):
            return True
        seen.add(id(exc))
        exc = exc.__cause__ or exc.__context__
    return False


@app.get("/security")
def get_security_data():
    symbol = request.args.get("symbol")
    start_date = request.args.get("startdate")

    # Validate required parameters.
    if not symbol:
        return jsonify({
            "error": "Missing required parameter: symbol"
        }), 400

    if not start_date:
        return jsonify({
            "error": "Missing required parameter: start-date"
        }), 400

    # Validate date format.
    try:
        datetime.strptime(start_date, "%Y-%m-%d")
    except ValueError:
        return jsonify({
            "error": "start-date must be in YYYY-MM-DD format"
        }), 400

    try:
        ticker = yf.Ticker(symbol)

        # ------------------------------------------------------------------
        # Ticker information
        # ------------------------------------------------------------------
        # ticker.info returns a dictionary containing information such as:
        # longName, sector, industry, marketCap, currency, exchange, etc.
        info = ticker.info

        # ------------------------------------------------------------------
        # Historical daily prices
        # ------------------------------------------------------------------
        history = ticker.history(
            start=start_date,
            interval="1d",
            auto_adjust=False
        )

        if not history.empty:
            # Make the DataFrame index explicit so it can be serialized.
            history = history.reset_index()
            history = history.drop(columns=["Adj Close", "Volume"], errors="ignore")
            # Convert pandas Timestamp objects to JSON-compatible strings.
            history["Date"] = history["Date"].dt.strftime("%Y-%m-%d")

            # Float columns must be converted to object before replacing NaN.
            history = history.astype(object).where(history.notna(), "NaN")

            history_data = history.to_dict(orient="records")
        else:
            history_data = []

        # ------------------------------------------------------------------
        # Response
        # ------------------------------------------------------------------
        return jsonify({
            "info": info,
            "history": history_data,
            "isin": ticker.isin
        })

    except Exception as exc:
        if _is_upstream_unavailable(exc):
            # 503 + error_kind is the contract the backend uses to pause and resume automatic updates.
            return jsonify({
                "error": str(exc),
                "error_kind": UPSTREAM_UNAVAILABLE
            }), 503
        return jsonify({
            "error": str(exc)
        }), 500


if __name__ == "__main__":
    app.run(
        host="127.0.0.1",
        port=7001,
        debug=True,
        use_reloader=False  # the reloader would spawn an unowned child; supervision needs a single process
    )