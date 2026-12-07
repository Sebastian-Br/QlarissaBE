@echo off
rem Requires market_state_exchanges.json (copy market_state_exchanges.example.json, which is only a placeholder; see EXCHANGES_FILE in the script) and QLARISSA_SERVICE_API_KEY in the environment (never pass it as an argument or store it in a file).
mamba run -n Qlarissa_yfinance python market_state_poller.py
