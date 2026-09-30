# Explicit deployment metadata, keyed to database + network identity. Never infer CRS.
require 'json'
#
# Helper used by export_to_desktop.rb. Builds the 'cctech-context' metadata embedded at the
# top of the export CSV: unit mode, coordinate system, elevation datum and profile revision.
# Reads optional %LOCALAPPDATA%\CCTech\AccWaterConnectorDesktop\model-contexts.json, whose
# 'profiles' are matched to the open network by database GUID + network type + network ID.
# Writes nothing. Without a matching profile, CRS/datum stay nil (never guessed).
require_relative 'target_inspection'
module CCTechModelContext
  # Returns the context Hash for the current network. Raises on an oversized config file,
  # duplicate matching profiles, or invalid/blank/control-character profile values.
  def self.capture(app)
    identity=CCTechTargetInspection.identity(app)
    context={'unitMode'=>'wspro-native','coordinateSystem'=>nil,'elevationDatum'=>nil,'profileRevision'=>nil}
    path=File.join(ENV.fetch('LOCALAPPDATA'),'CCTech','AccWaterConnectorDesktop','model-contexts.json')
    return context unless File.file?(path)
    raise 'Model context configuration exceeds 1 MiB' if File.size(path)>1024*1024
    entries=JSON.parse(File.read(path)).fetch('profiles')
    matches=entries.select { |p| p['target']==identity }
    raise 'Duplicate model context profiles' if matches.length>1
    return context if matches.empty?
    profile=matches.first
    ['coordinateSystem','elevationDatum','profileRevision'].each do |key|
      value=profile[key]
      raise "Invalid model context #{key}" unless value.is_a?(String) && !value.strip.empty? && value.length<=200 && value !~ /[\x00-\x1f]/
      context[key]=value
    end
    context
  end
end
